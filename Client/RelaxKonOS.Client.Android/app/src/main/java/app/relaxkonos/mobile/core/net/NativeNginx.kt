package app.relaxkonos.mobile.core.net

import java.time.Instant
import org.json.JSONObject

data class NginxObservation<T>(val coverage: String, val rows: List<T>)
data class NginxInstance(val ref: String, val processState: String)
data class NginxSite(val names: List<String?>, val listeners: List<String?>, val explicitTls: Boolean,
    val targets: List<NginxFieldTarget> = emptyList(), val allowNamePort: Boolean = false)
enum class NginxField { ServerName, ListenPort, Certificate }
data class NginxFieldTarget(val revision: String, val site: String, val field: String, val kind: NginxField, val before: String) {
    fun valid(value: String): Boolean = when (kind) {
        NginxField.ServerName -> value != before && value.length in 1..253 &&
            value.all { it in "abcdefghijklmnopqrstuvwxyz0123456789.-" }
        NginxField.Certificate -> (before == "primary" && value == "alternate") || (before == "alternate" && value == "primary")
        NginxField.ListenPort -> validListener(before) && validPort(value) && before.substringAfterLast(':') != value
    }
    companion object {
        fun validListener(value: String): Boolean {
            if (!validPort(value.substringAfterLast(':'))) return false
            val host = value.substringBeforeLast(':')
            if (host == "127.0.0.1" || host == "[::1]") return true
            if (host.startsWith("[fd") && host.endsWith(']') && host.length in 8..41) {
                val literal = host.substring(1, host.lastIndex)
                if (':' !in literal || literal.any { it !in "0123456789abcdef:" }) return false
                // OkHttp parses and canonicalizes an IPv6 literal without resolving names.
                return try {
                    okhttp3.HttpUrl.Builder().scheme("http").host(literal).build().host == literal
                } catch (_: IllegalArgumentException) { false }
            }
            if (host.length !in 8..15) return false
            val parts = host.split('.')
            if (parts.size != 4 || parts.any {
                    val octet = it.toIntOrNull()
                    octet == null || octet !in 0..255 || octet.toString() != it
                }) return false
            return parts[0] == "10" || (parts[0] == "172" && parts[1].toInt() in 16..31) ||
                (parts[0] == "192" && parts[1] == "168")
        }

        fun validPort(value: String) = value.length in 4..5 && value.first() != '0' &&
            value.all { it in '0'..'9' } && value.toInt() in 1024..65535
    }
}
data class NginxPortEdit(val target: NginxFieldTarget, val port: String) {
    val after get() = target.before.substringBeforeLast(':') + ":" + port
}
data class NginxFieldIntent(val instance: String, val target: NginxFieldTarget, val value: String,
    val portEdit: NginxPortEdit? = null) {
    val after get() = when (target.kind) {
        NginxField.ServerName, NginxField.Certificate -> value
        NginxField.ListenPort -> target.before.substringBeforeLast(':') + ":" + value
    }
    fun body(): JsonBody {
        require(target.valid(value))
        val change = JSONObject().put("fieldRef", target.field)
        when (target.kind) {
            NginxField.ServerName -> change.put("kind", "serverName").put("name", value)
            NginxField.Certificate -> change.put("kind", "certificate").put("certificateSlot", value)
            NginxField.ListenPort -> change.put("kind", "listenPort").put("port", value.toInt())
        }
        val changes = org.json.JSONArray().put(change)
        portEdit?.let { edit ->
            require(target.kind == NginxField.ServerName && edit.target.kind == NginxField.ListenPort &&
                edit.target.revision == target.revision && edit.target.site == target.site &&
                edit.target.field != target.field && edit.target.valid(edit.port))
            changes.put(JSONObject().put("fieldRef", edit.target.field).put("kind", "listenPort").put("port", edit.port.toInt()))
        }
        return JsonBody().string("kind", "update").string("expectedRevision", target.revision)
            .string("siteRef", target.site).raw("changes", changes.toString())
    }
    override fun toString() = "NginxFieldIntent"
}
data class NginxFieldReview(val intent: NginxFieldIntent, val reviewId: String, val expires: Instant,
    val reload: Boolean, val first: Int, val last: Int) {
    override fun toString() = "NginxFieldReview"
}
data class NginxFieldReceipt(val id: String, val outcome: String) {
    val pending get() = outcome in setOf("inProgress", "recoveryRequired", "unconfirmed")
}

internal object NativeNginxWire {
    private val digest = Regex("[0-9a-f]{64}")
    private val domain = Regex("[a-zA-Z0-9.*_-]{1,253}")
    private fun JSONObject.optional(key: String): String? = get(key).let { if (it === JSONObject.NULL) null else it as String }
    private fun JSONObject.ref(key: String, prefix: String) = (get(key) as String).also {
        require(it.startsWith(prefix) && it.drop(prefix.length).matches(digest))
    }
    private fun JSONObject.rows(key: String) = getJSONArray(key).let { array ->
        List(array.length()) { array.getJSONObject(it) }
    }
    private fun JSONObject.coverage(): String {
        val summary = getJSONObject("summary")
        Instant.parse(summary.get("observedAtUtc") as String)
        return ObservationSummaryWire.coverage(summary)
    }
    private fun JSONObject.readable() {
        val actions = rows("actions")
        require(actions.distinctBy { it.get("action") as String }.size == actions.size)
        require(actions.single { it.get("action") == "read" }.get("availability") == "allowed")
    }

    fun instances(payload: String): NginxObservation<NginxInstance> {
        val json = JSONObject(payload)
        val coverage = json.coverage()
        val result = json.rows("items").map { item ->
            item.readable()
            val state = item.get("processState") as String
            require(state in setOf("running", "stopped", "unknown"))
            require(!(item.get("diverged") as Boolean) || state == "unknown")
            val sources = item.getJSONArray("sources")
            require(sources.length() > 0)
            NginxInstance(item.ref("instanceRef", "ni_"), state)
        }
        require(result.distinctBy { it.ref }.size == result.size)
        require(result.isEmpty() || coverage in setOf("complete", "partial"))
        return NginxObservation(coverage, result)
    }

    fun review(intent: NginxFieldIntent, payload: String): NginxFieldReview {
        val json = JSONObject(payload)
        val id = (json.get("reviewId") as String).also { require(it.matches(Regex("nr_[a-f0-9]{80}"))) }
        val expiry = Instant.parse(json.get("expiresAtUtc") as String)
        require(expiry.epochSecond == id.substring(3, 19).toLong(16))
        val differences = json.rows("differences")
        require(differences.size == if (intent.portEdit == null) 1 else 2)
        intent.portEdit?.let { edit ->
            val listener = differences[1]
            require(listener.get("field") == "ListenPort" && listener.get("redacted") == false &&
                listener.get("before") == edit.target.before && listener.get("after") == edit.after)
        }
        val change = differences.first()
        require(change.get("field") == intent.target.kind.name && change.get("redacted") == false
            && change.get("before") == intent.target.before && change.get("after") == intent.after
            && json.get("expectedRevision") == intent.target.revision)
        val first = json.get("firstLine") as Int
        val last = json.get("lastLine") as Int
        require(first > 0 && last >= first)
        return NginxFieldReview(intent, id, expiry, json.get("requiresReload") as Boolean, first, last)
    }

    fun receipt(id: String, payload: String): NginxFieldReceipt {
        val json = JSONObject(payload)
        require(json.get("operationId") == id)
        val outcome = json.get("outcome") as String
        require(json.get("refreshRequired") == (outcome != "inProgress"))
        val switched = json.get("switched")
        val valid = json.get("validationPassed")
        val reload = json.get("reloadConfirmed")
        val probe = json.get("probePassed")
        require(listOf(switched, valid, reload, probe).all { it === JSONObject.NULL || it is Boolean })
        val stage = json.get("stage") as String
        val none = switched === JSONObject.NULL && valid === JSONObject.NULL &&
            reload === JSONObject.NULL && probe === JSONObject.NULL
        val failed = switched == true && (
            valid == false && reload === JSONObject.NULL && probe === JSONObject.NULL ||
                valid == true && reload == false && probe === JSONObject.NULL ||
                valid == true && reload == true && probe == false)
        val checkpoint = when (stage) {
            "Preparing", "Switching" -> none
            "Switched" -> switched == true && valid === JSONObject.NULL && reload === JSONObject.NULL && probe === JSONObject.NULL
            "Reloading" -> switched == true && valid == true && reload === JSONObject.NULL && probe === JSONObject.NULL
            "Reloaded" -> switched == true && valid == true && reload == true && probe === JSONObject.NULL
            "Restoring", "RestoredDisk", "RestoringService" -> failed
            else -> false
        }
        if (outcome !in listOf("inProgress", "unconfirmed", "recoveryRequired"))
            require(stage == outcome.replaceFirstChar { it.uppercaseChar() })
        require(when (outcome) {
            "verified" -> switched == true && valid == true && reload == true && probe == true
            "diskVerified" -> switched == true && valid == true && reload === JSONObject.NULL && probe === JSONObject.NULL
            "validationFailed" -> switched == false && valid == false && reload === JSONObject.NULL && probe === JSONObject.NULL
            "reconciledCandidate", "reconciledOriginal" ->
                switched === JSONObject.NULL && valid == true && reload === JSONObject.NULL && probe != false
            "restored" -> failed
            "rejected", "conflict" -> outcome == "rejected" && none ||
                switched == false && valid === JSONObject.NULL && reload === JSONObject.NULL && probe === JSONObject.NULL
            "inProgress" -> checkpoint
            "unconfirmed" -> if (stage == "Unconfirmed") none else
                checkpoint && stage in listOf("Switching", "Reloading", "RestoringService")
            "recoveryRequired" -> if (stage == "RecoveryRequired") none else
                checkpoint && stage in listOf("Switched", "Reloaded", "Restoring", "RestoredDisk")
            else -> false
        })
        return NginxFieldReceipt(id, outcome)
    }

    fun sites(payload: String): NginxObservation<NginxSite> {
        val json = JSONObject(payload)
        val coverage = json.coverage()
        val revision = json.optional("revision")
        require(revision == null || coverage == "complete" && revision.matches(digest))
        if (json.optional("createTargetRef") != null) {
            require(revision != null)
            json.ref("createTargetRef", "nc_")
        }
        val seen = mutableSetOf<String>()
        val rows = json.rows("items").map { row ->
            row.readable()
            require(seen.add(row.ref("siteRef", "ns_")) && row.optional("revision") == revision)
            val fields = mutableSetOf<String>()
            fun values(key: String) = row.rows(key).map { field ->
                require(fields.add(field.ref("fieldRef", "nf_")))
                require(field.get("isIncluded") is Boolean && field.get("isInherited") is Boolean)
                field.optional("value")?.also { value ->
                    require(when (key) {
                        "names" -> value.matches(domain)
                        "listeners" -> value.length in 1..128 && value.all { it in "0123456789abcdefABCDEF.:[]*" }
                        "locations" -> value == "/"
                        else -> false
                    })
                }
            }
            values("roots")
            values("locations")
            val names = values("names")
            val listeners = values("listeners")
            val tls = row.get("explicitTls") as Boolean
            val targets = mutableListOf<NginxFieldTarget>()
            fun offer(action: String, key: String, kind: NginxField, displayed: List<String?>) {
                if (row.rows("actions").none { it.get("action") == action && it.get("availability") == "allowed" }) return
                val field = row.rows(key).single()
                require(field.get("isIncluded") == false && field.get("isInherited") == false)
                val before = requireNotNull(displayed.single())
                if (kind == NginxField.ListenPort) {
                    require(NginxFieldTarget.validListener(before))
                }
                targets += NginxFieldTarget(requireNotNull(revision), row.ref("siteRef","ns_"),
                    field.ref("fieldRef","nf_"), kind, before)
            }
            offer("previewName", "names", NginxField.ServerName, names)
            offer("previewPort", "listeners", NginxField.ListenPort, listeners)
            val joint = row.rows("actions").any {
                it.get("action") == "previewNamePort" && it.get("availability") == "allowed"
            }
            require(!joint || targets.size == 2)
            val certificate = row.get("certificate")
            val offered = row.rows("actions").any {
                it.get("action") == "previewCertificate" && it.get("availability") == "allowed"
            }
            require(offered == (certificate !== JSONObject.NULL))
            if (offered) {
                require(tls && certificate is JSONObject && coverage == "complete")
                val ref = certificate.ref("fieldRef", "nf_")
                require(fields.add(ref) && certificate.get("isIncluded") == false && certificate.get("isInherited") == false)
                val slot = certificate.get("value") as String
                require(slot == "primary" || slot == "alternate")
                targets += NginxFieldTarget(requireNotNull(revision), row.ref("siteRef", "ns_"), ref, NginxField.Certificate, slot)
            }
            NginxSite(names, listeners, tls, targets, joint)
        }
        require(rows.isEmpty() || coverage in setOf("complete", "partial"))
        return NginxObservation(coverage, rows)
    }
}
