package app.relaxkonos.mobile.core.net

import org.json.JSONArray
import org.json.JSONObject

/**
 * Host component state, mirrored from `RelaxKonOS.Protocol.ManagedRuntimes.ComponentLifecycleContracts`.
 *
 * The component center reads one normalized state per component, freezes the change the user chose and
 * submits it through the owning domain's installation ledger. It never invents a package, version,
 * download URL or executable path: a package change freezes the host's own candidate and an archive
 * change names one of the host's pinned releases.
 */
object ComponentRoutes {
    const val ROOT = "/api/v1.0/components"
    private val idRule = Regex("[a-z0-9][a-z0-9-]{1,39}")
    fun state(componentId: String): String {
        require(idRule.matches(componentId)) { "Invalid component id" }
        return "$ROOT/$componentId/state"
    }

    fun plan(componentId: String): String {
        require(idRule.matches(componentId)) { "Invalid component id" }
        return "$ROOT/$componentId/plan"
    }
}

/** The three changes the Android component center can freeze; repair/rollback stay in the runtime pages. */
enum class ComponentChange(val wire: String) {
    Install("Install"),
    Update("Update"),
    Uninstall("Uninstall"),
}

/** One declared install mode for this host, even when the state itself cannot be read. */
data class ComponentModeSupport(
    val mode: String,
    val platform: String,
    val available: Boolean,
    val problemCode: String?,
)

/** The normalized lifecycle state one adapter reported. */
data class ComponentState(
    val componentId: String,
    val hostId: String,
    val revision: Long,
    val ownership: String,
    val mode: String,
    val target: String,
    val activeVersion: String?,
    val recoveryRequired: Boolean,
)

/** One trusted pinned archive the host offers for this component and platform. */
data class ComponentPinnedArchive(
    val releaseId: String,
    val version: String,
    val rid: String,
    val sourceUri: String,
    val sha256: String,
    val format: String,
    val maximumBytes: Long,
    val affectedComponents: List<String>,
)

/**
 * Either the state or the reasons it is unavailable. [modes] is present even without a state, so the
 * screen can distinguish "this platform does not support the component" from "this build cannot read
 * it"; [problems] carries the stable `component.*` codes. [pinnedArchives] is the host's own trusted
 * list for an archive component: the client never invents a version or a download location.
 */
data class ComponentInstalledPackage(val packageName: String, val version: String, val architecture: String, val executableSha256: String)

data class ComponentDecision(val mode: String?, val action: String, val availability: String, val reason: String?)

data class ComponentStateView(
    val componentId: String,
    val state: ComponentState?,
    val modes: List<ComponentModeSupport>,
    val problems: List<String>,
    val pendingOperationId: String?,
    val outcome: String,
    val actions: List<ComponentDecision>,
    val operationStatus: String,
    val pinnedArchives: List<ComponentPinnedArchive> = emptyList(),
    val pinRevision: Long = 0,
    val committedOperationId: String? = null,
    val installedPackage: ComponentInstalledPackage? = null,
    val externalPackageChange: Boolean = false,
    val recordedPackageVersion: String? = null,
) {
    val recoveryRequired: Boolean get() = operationStatus == "recoveryRequired"

    fun canEnter(action: String): Boolean = state != null && actions.any {
        it.mode == state.mode && it.action == action && it.availability in setOf("allowed", "requiresConfirmation")
    }

    val version: String? get() = state?.activeVersion

    val ownership: String? get() = state?.ownership

    val unsupported: Boolean get() = state == null && outcome == "unsupported"

    val installed: Boolean get() = ownership == "managed" || ownership == "external"
}

object ComponentWire {
    /** Server enums use JsonStringEnumConverter without a naming policy: "Managed", "SystemPackage". */
    private fun componentOwnership(raw: String): String = when (raw.lowercase()) {
        "unknown", "absent", "external", "managed" -> raw.lowercase()
        else -> throw IllegalArgumentException("Unknown component ownership")
    }

    private fun componentMode(raw: String): String = when (raw.lowercase()) {
        "systempackage" -> "systemPackage"
        "managedarchive" -> "managedArchive"
        "nativeinstaller" -> "nativeInstaller"
        else -> throw IllegalArgumentException("Unknown component mode")
    }

    private fun observation(summary: JSONObject): String {
        val time = java.time.OffsetDateTime.parse(summary.getString("observedAtUtc"))
        require(time.offset == java.time.ZoneOffset.UTC)
        val sources = summary.getJSONArray("sources")
        val ids = mutableSetOf<String>()
        var succeeded = false
        var failed = false
        var complete = true
        require(sources.length() > 0)
        for (index in 0 until sources.length()) {
            val source = sources.getJSONObject(index)
            val id = source.getString("sourceId")
            require(id.isNotBlank() && ids.add(id))
            val issues = source.getJSONArray("issues")
            val status = source.getString("status")
            when (status) {
                "succeeded" -> succeeded = true
                "failed" -> failed = true
                "unsupported" -> Unit
                else -> throw IllegalArgumentException("Invalid observation status")
            }
            require(status == "succeeded" || issues.length() > 0)
            if (status != "succeeded" || issues.length() > 0) complete = false
            for (i in 0 until issues.length()) {
                val issue = issues.getJSONObject(i)
                require(issue.getString("sourceId") == id && issue.getString("code").isNotBlank()
                    && issue.get("retryable") is Boolean)
            }
        }
        val outcome = when {
            complete -> "complete"
            succeeded -> "partial"
            failed -> "unavailable"
            else -> "unsupported"
        }
        require(summary.getString("outcome") == outcome)
        return outcome
    }

    // JSONObject numeric and boolean getters otherwise accept strings and truncate fractions.
    private fun JSONObject.counter(name: String): Long = when (val value = get(name)) {
        is Int -> value.toLong()
        is Long -> value
        else -> throw IllegalArgumentException("Invalid component counter")
    }

    private fun JSONObject.flag(name: String): Boolean =
        get(name) as? Boolean ?: throw IllegalArgumentException("Invalid component flag")

    fun stateView(payload: String, expectedComponentId: String): ComponentStateView {
        val value = JSONObject(payload)
        require(value.getString("componentId") == expectedComponentId) { "Component identity changed" }

        val state = if (value.isNull("state")) null else {
            val stateValue = value.getJSONObject("state")
            require(stateValue.getString("componentId") == expectedComponentId) { "Component state identity changed" }
            val target = stateValue.getJSONObject("target")
            ComponentState(
                componentId = expectedComponentId,
                hostId = stateValue.getString("hostId").also { require(it.isNotBlank()) },
                revision = stateValue.counter("revision"),
                ownership = componentOwnership(stateValue.getString("ownership")),
                mode = componentMode(stateValue.getString("mode")),
                target = listOf("os", "architecture", "serviceHost").joinToString(" / ") { target.getString(it) },
                activeVersion = stateValue.optNullableString("activeVersion"),
                recoveryRequired = stateValue.flag("recoveryRequired"),
            )
        }

        val outcome = observation(value.getJSONObject("observation"))
        require(outcome != "complete" || state != null)
        require(state == null || outcome == "complete" || outcome == "partial")
        val modeArray = value.getJSONArray("modes")
        val modes = (0 until modeArray.length()).map { index ->
            val mode = modeArray.getJSONObject(index)
            ComponentModeSupport(
                mode = componentMode(mode.getString("mode")),
                platform = mode.getString("platform"),
                available = mode.flag("available"),
                problemCode = mode.optNullableString("problemCode"),
            )
        }

        val problemArray = value.getJSONArray("problems")
        val problems = (0 until problemArray.length()).map { problemArray.getString(it) }

        val pinArray = value.optJSONArray("pinnedArchives") ?: JSONArray()
        val pins = (0 until pinArray.length()).map { index ->
            val pin = pinArray.getJSONObject(index)
            val releaseId = pin.getString("releaseId")
            val version = pin.getString("version")
            val sha256 = pin.getString("sha256")
            val sourceUri = pin.getString("sourceUri")
            require(releaseId.isNotBlank() && version.isNotBlank()) { "Pinned archive identity is incomplete" }
            require(sha256.length == 64 && sha256.all { it in "0123456789abcdefABCDEF" }) { "Pinned archive digest is invalid" }
            require(sourceUri.startsWith("https://")) { "Pinned archive source is not HTTPS" }
            val affected = pin.optJSONArray("affectedComponents") ?: JSONArray()
            ComponentPinnedArchive(
                releaseId = releaseId,
                version = version,
                rid = pin.getString("rid"),
                sourceUri = sourceUri,
                sha256 = sha256.lowercase(),
                format = pin.getString("format"),
                maximumBytes = pin.optLong("maximumBytes", 0),
                affectedComponents = (0 until affected.length()).map { affected.getString(it) },
            )
        }
        // A pinned bundle may serve several components, but it may never be applied to one it does not name.
        require(pins.all { expectedComponentId in it.affectedComponents }) {
            "Pinned archive does not apply to this component"
        }

        val decisions = value.getJSONArray("actions")
        val actions = (0 until decisions.length()).map { i ->
            val entry = decisions.getJSONObject(i)
            require(entry.has("mode"))
            val mode = if (entry.isNull("mode")) null else componentMode(entry.getString("mode"))
            require(mode == null || modes.any { it.mode == mode })
            val decision = entry.getJSONObject("decision")
            val action = decision.getString("action")
            require(action in setOf("install", "update", "uninstall", "register", "recover", "repair", "rollback"))
            val availability = decision.getString("availability")
            require(availability in setOf("allowed", "requiresConfirmation", "denied", "unknown"))
            require(decision.has("reasonCode"))
            val reason = decision.optNullableString("reasonCode")
            require(if (availability == "allowed") reason == null else !reason.isNullOrBlank())
            require(state != null || availability in setOf("unknown", "denied"))
            ComponentDecision(mode, action, availability, reason)
        }
        require(actions.distinctBy { it.mode to it.action }.size == actions.size)
        val operation = value.getString("operationStatus")
        val pending = value.optNullableString("pendingOperationId")
        require(when (operation) {
            "none" -> pending == null && state?.recoveryRequired != true
            "active" -> !pending.isNullOrBlank()
            "recoveryRequired" -> !pending.isNullOrBlank() && state?.recoveryRequired == true
            "reviewRequired" -> true
            else -> false
        })
        require(actions.none {
            it.availability in setOf("allowed", "requiresConfirmation") &&
                operation != (if (it.action == "recover") "recoveryRequired" else "none")
        })
        return ComponentStateView(
            outcome = outcome,
            actions = actions,
            componentId = expectedComponentId,
            state = state,
            modes = modes,
            problems = problems,
            pendingOperationId = pending,
            operationStatus = operation,
            pinnedArchives = pins,
            pinRevision = if (value.has("pinRevision")) value.counter("pinRevision") else 0L,
            committedOperationId = value.optNullableString("committedOperationId"),
            installedPackage = value.optJSONObject("installedPackage")?.let {
                ComponentInstalledPackage(it.getString("packageName"), it.getString("version"), it.getString("architecture"), it.getString("executableSha256"))
            },
            externalPackageChange = if (value.has("externalPackageChange")) value.flag("externalPackageChange") else false,
            recordedPackageVersion = value.optNullableString("recordedPackageVersion"),
        )
    }

    /**
     * Builds the freeze request from the state the user was shown. Package components freeze the
     * host's own candidate, so no source/release id is invented on the client; an archive component
     * names one of the host's pinned releases and the pin revision it was read from. The expected
     * revision makes a concurrent host change a conflict instead of a silently different plan.
     */
    fun planBody(componentId: String, change: ComponentChange, state: ComponentState,
        keepData: Boolean, idempotencyKey: String, pin: ComponentPinnedArchive? = null,
        pinRevision: Long = 0): JsonBody = JsonBody()
        .string("componentId", componentId)
        .string("hostId", state.hostId)
        .string("change", change.wire)
        .raw("expectedRevision", state.revision.toString())
        .string("mode", when (state.mode) {
            "systemPackage" -> "SystemPackage"
            "managedArchive" -> "ManagedArchive"
            "nativeInstaller" -> "NativeInstaller"
            else -> throw IllegalArgumentException("Unknown component mode")
        })
        .string("sourceId", pin?.let { "host-pins" })
        .raw("expectedSourceRevision", (if (pin != null) pinRevision else 0).toString())
        .raw("expectedTrustRevision", "0")
        .string("releaseId", pin?.releaseId)
        .string("requestedVersion", pin?.version)
        .bool("keepData", keepData)
        .string("idempotencyKey", idempotencyKey)

    /**
     * A frozen proposal. `request` and `target` are kept as the host returned them and are submitted
     * back inside [ComponentFrozenInstallationRequest]; [problems] is empty only when the change is
     * allowed.
     */
    fun plan(payload: String, expectedComponentId: String, expectedChange: ComponentChange): ComponentPlanResult {
        val value = JSONObject(payload)
        val request = if (value.isNull("request")) null else value.getJSONObject("request")
        val target = if (value.isNull("target")) null else value.getJSONObject("target")
        if (request != null) {
            require(request.getString("componentId") == expectedComponentId) { "Planned component changed" }
            require(request.getString("change").equals(expectedChange.wire, ignoreCase = true)) { "Planned change changed" }
            if (componentMode(request.getString("mode")) == "nativeInstaller" && target != null) {
                require(expectedComponentId == "tailscale" && componentMode(target.getString("mode")) == "nativeInstaller")
                require(target.optJSONObject("archive") == null && target.optJSONObject("package") == null && target.optJSONObject("pin") == null)
                val installer = target.getJSONObject("installer")
                val version = installer.getString("version")
                val arch = when (installer.getString("rid")) { "win-x64" -> "amd64"; "win-arm64" -> "arm64"; else -> error("Unsupported MSI architecture") }
                require(version.matches(Regex("[0-9]+\\.[0-9]+\\.[0-9]+")) && installer.getString("format") == "msi")
                val file = "tailscale-setup-$version-$arch.msi"
                require(installer.getString("fileName") == file && installer.getString("downloadUrl") == "https://pkgs.tailscale.com/stable/$file")
                require(installer.getString("sha256").matches(Regex("[a-fA-F0-9]{64}")))
            }
        }
        val problemArray = value.optJSONArray("problems") ?: JSONArray()
        val problems = (0 until problemArray.length()).map { problemArray.getString(it) }
        val noteArray = value.optJSONArray("notes") ?: JSONArray()
        val notes = (0 until noteArray.length()).map { noteArray.getString(it) }
        return ComponentPlanResult(
            componentId = expectedComponentId,
            change = expectedChange,
            problems = problems,
            notes = notes,
            requestJson = request?.toString(),
            targetJson = target?.toString(),
        )
    }
}

/** One frozen component change; submission goes through the owning domain's installation ledger. */
data class ComponentPlanResult(
    val componentId: String,
    val change: ComponentChange,
    val problems: List<String>,
    val notes: List<String>,
    val requestJson: String?,
    val targetJson: String?,
) {
    val allowed: Boolean get() = problems.isEmpty() && requestJson != null && targetJson != null
    val hostId: String? get() = requestJson?.let(::JSONObject)?.optNullableString("hostId")
    val expectedRevision: Long? get() = requestJson?.let(::JSONObject)?.getLong("expectedRevision")
    private val artifact: JSONObject? get() = targetJson?.let(::JSONObject)?.let {
        it.optJSONObject("installer") ?: it.optJSONObject("package") ?: it.optJSONObject("pin") ?: it.optJSONObject("installedPackage")
    }
    val version: String? get() = artifact?.optNullableString("version")
    val source: String? get() = artifact?.let { it.optNullableString("downloadUrl") ?: it.optNullableString("sourceUri") ?: it.optNullableString("baseUri") }
    val sha256: String? get() = artifact?.let { it.optNullableString("sha256") ?: it.optNullableString("executableSha256") }
}

