package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class NativeNginxHttpTest {
    @Test fun stagesMustMatchTheRecordedDispatchAndEvidence() {
        val id = java.util.UUID.randomUUID().toString()
        var count = 0
        fun checkStage(outcome: String, stage: String, switched: Boolean?, valid: Boolean?, reload: Boolean?, probe: Boolean?) {
            val row = JSONObject().put("operationId", id).put("outcome", outcome).put("stage", stage)
                .put("switched", switched ?: JSONObject.NULL).put("validationPassed", valid ?: JSONObject.NULL)
                .put("reloadConfirmed", reload ?: JSONObject.NULL).put("probePassed", probe ?: JSONObject.NULL)
                .put("refreshRequired", outcome != "inProgress")
            fun read() = NativeNginxWire.receipt(id, row.toString())
            assertEquals(outcome, read().outcome)
            for ((key, bad) in listOf("stage" to "Unknown", "refreshRequired" to (outcome == "inProgress"),
                    "probePassed" to (probe != true))) {
                val original = row.get(key)
                row.put(key, bad)
                assertThrows(IllegalArgumentException::class.java) { read() }
                row.put(key, original)
            }
            count++
        }
        checkStage("verified", "Verified", true, true, true, true)
        checkStage("diskVerified", "DiskVerified", true, true, null, null)
        checkStage("rejected", "Rejected", null, null, null, null)
        checkStage("rejected", "Rejected", false, null, null, null)
        checkStage("conflict", "Conflict", false, null, null, null)
        checkStage("validationFailed", "ValidationFailed", false, false, null, null)
        checkStage("unconfirmed", "Unconfirmed", null, null, null, null)
        checkStage("recoveryRequired", "RecoveryRequired", null, null, null, null)
        checkStage("inProgress", "Preparing", null, null, null, null)
        fun checkpoint(stage: String, switched: Boolean?, valid: Boolean?, reload: Boolean?, probe: Boolean?) {
            checkStage("inProgress", stage, switched, valid, reload, probe)
            val interrupted = if (stage in listOf("Switching", "Reloading", "RestoringService"))
                "unconfirmed" else "recoveryRequired"
            checkStage(interrupted, stage, switched, valid, reload, probe)
        }
        checkpoint("Switching", null, null, null, null)
        checkpoint("Switched", true, null, null, null)
        checkpoint("Reloading", true, true, null, null)
        checkpoint("Reloaded", true, true, true, null)
        for ((valid, reload, probe) in listOf(Triple(false, null, null), Triple(true, false, null), Triple(true, true, false))) {
            checkStage("restored", "Restored", true, valid, reload, probe)
            for (stage in listOf("Restoring", "RestoredDisk", "RestoringService"))
                checkpoint(stage, true, valid, reload, probe)
        }
        assertEquals(38, count)
    }

    @Test fun reconciliationReportsOnlyFreshEvidence() {
        val operation = java.util.UUID.randomUUID().toString()
        for (name in listOf("Candidate", "Original")) {
            val receipt = JSONObject().put("operationId", operation).put("outcome", "reconciled$name")
                .put("stage", "Reconciled$name").put("switched", JSONObject.NULL).put("validationPassed", true)
                .put("reloadConfirmed", JSONObject.NULL).put("refreshRequired", true)
            fun read() = NativeNginxWire.receipt(operation, receipt.toString())
            for (probe in listOf(true, JSONObject.NULL)) {
                receipt.put("probePassed", probe)
                assertFalse(read().pending)
            }
            for ((key, value) in listOf("stage" to "Verified", "switched" to true, "validationPassed" to false,
                    "reloadConfirmed" to true, "probePassed" to false)) {
                val saved = receipt.get(key)
                receipt.put(key, value)
                assertThrows(IllegalArgumentException::class.java) { read() }
                receipt.put(key, saved)
            }
        }
    }

    private val id = "a".repeat(64)
    private val root = "/api/v1.0/webservers/native"
    private val summary = """{"observedAtUtc":"2026-12-24T12:00:00Z","outcome":"complete",
        "sources":[{"sourceId":"nginx.config","status":"succeeded","issues":[]}]}"""
    private val read = """[{"action":"read","availability":"allowed","reasonCode":null}]"""
    private val instances = """{"summary":$summary,"items":[{"instanceRef":"ni_$id","sources":["Service","MasterProcess"],
        "processState":"running","diverged":false,"actions":$read}]}"""
    private val sites = """{"summary":$summary,"revision":"$id","createTargetRef":null,
        "items":[{"siteRef":"ns_$id","revision":"$id","actions":$read,"names":[],"locations":[],"certificate":null,"explicitTls":true,
        "listeners":[{"fieldRef":"nf_$id","value":"[::]:443","isIncluded":false,"isInherited":false}],"roots":[]}]}"""

    @Test fun authenticatedRead() = runTest {
        val requests = mutableListOf<String>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val route = exchange.requestURI.toString()
            requests += "${exchange.requestMethod} $route ${exchange.requestHeaders.getFirst("Authorization")}"
            val response = when (route) { "/api/v1.0/webservers" -> "[]"; root -> instances; else -> sites }
            val bytes = response.toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val url = "http://127.0.0.1:${server.address.port}"
            assertTrue((api.webServers(url, "local") as ApiResult.Success).value.isEmpty())
            val instance = (api.nativeNginx(url, "local") as ApiResult.Success).value.rows.single()
            val site = (api.nativeNginxSites(url, "local", instance.ref) as ApiResult.Success).value.rows.single()
            assertTrue(site.explicitTls)
            assertEquals("[::]:443", site.listeners.single())
            assertEquals(listOf("GET /api/v1.0/webservers Bearer local", "GET $root Bearer local", "GET $root/ni_$id/sites Bearer local"), requests)
        } finally { server.stop(0) }
    }

    @Test fun incompleteAndInvalidEvidence() {
        val json = JSONObject(sites)
        json.getJSONObject("summary").put("outcome", "partial").getJSONArray("sources")
            .getJSONObject(0).getJSONArray("issues")
            .put(JSONObject("""{"sourceId":"nginx.config","code":"nginx.denied","retryable":true}"""))
        assertThrows(IllegalArgumentException::class.java) { NativeNginxWire.sites(json.toString()) }
        json.put("items", org.json.JSONArray()).put("revision", JSONObject.NULL)
        assertEquals("partial", NativeNginxWire.sites(json.toString()).coverage)
        assertThrows(IllegalArgumentException::class.java) { WebPublishingRoutes.nativeNginxSites("ni_$id/..") }
        assertThrows(IllegalArgumentException::class.java) { NativeNginxWire.sites(sites.replace("[::]:443", "/etc/private")) }
        val list = JSONObject(instances)
        list.getJSONArray("items").put(list.getJSONArray("items").get(0))
        assertThrows(IllegalArgumentException::class.java) { NativeNginxWire.instances(list.toString()) }
    }
    @Test fun scopedReviewAndImmutableReceipt() = runTest {
        val target = NginxFieldTarget(id, "ns_$id", "nf_$id", NginxField.ServerName, "original.example.test")
        val intent = NginxFieldIntent("ni_$id", target, "changed.example.test")
        roundTrip(intent, "serverName", "ServerName")
    }

    @Test fun scopedCertificateReviewAndReceipt() = runTest {
        val ref = "nf_" + "b".repeat(64)
        val payload = sites.replace(read, read.dropLast(1) + """,{"action":"previewCertificate","availability":"allowed","reasonCode":null}]""")
            .replace(""""certificate":null""", """"certificate":{"fieldRef":"$ref","value":"primary","isInherited":false,"isIncluded":false}""")
        val target = NativeNginxWire.sites(payload).rows.single().targets.single()
        assertEquals(NginxField.Certificate, target.kind)
        assertFalse(target.valid("primary"))
        assertFalse(target.valid("/etc/nginx/tls/site.key"))
        for (bad in listOf(payload.replace("primary", "other"), payload.replace(""""explicitTls":true""", """"explicitTls":false"""),
                payload.replace(ref, "nf_$id"), payload.replace("previewCertificate", "unknown"))) {
            assertThrows(IllegalArgumentException::class.java) { NativeNginxWire.sites(bad) }
        }
        roundTrip(NginxFieldIntent("ni_$id", target, "alternate"), "certificate", "Certificate")
    }

    @Test fun scopedPortReviewAndReceipt() = runTest {
        val payload = sites.replace(read, read.dropLast(1) + """,{"action":"previewPort","availability":"allowed","reasonCode":null}]""")
            .replace("[::]:443", "127.0.0.1:18084").replace(""""explicitTls":true""", """"explicitTls":false""")
        val target = NativeNginxWire.sites(payload).rows.single().targets.single()
        assertEquals(NginxField.ListenPort, target.kind)
        for (bad in listOf("18084", "01805", "1023", "65536", "-1080", "0.0.0.0:18085", "１２３４")) {
            assertFalse(target.valid(bad))
        }
        val tls = payload.replace(""""explicitTls":false""", """"explicitTls":true""")
        val https = NativeNginxWire.sites(tls).rows.single()
        assertTrue(https.explicitTls)
        assertEquals(target, https.targets.single())
        for (malformed in listOf(payload, tls).flatMap { row -> listOf(
                row.replace("127.0.0.1:", "0.0.0.0:"),
                row.replace("127.0.0.1:", "[::]:"),
                row.replace("127.0.0.1:", "[::ffff:127.0.0.1]:"),
                row.replace("127.0.0.1:", "[::1]:18084:"),
                row.replace(""""isIncluded":false""", """"isIncluded":true"""),
                row.replace(""""isInherited":false""", """"isInherited":true""")) }) {
            assertThrows(IllegalArgumentException::class.java) { NativeNginxWire.sites(malformed) }
        }
        roundTrip(NginxFieldIntent("ni_$id", target, "18085"), "listenPort", "ListenPort")
        for (row in listOf(payload, tls)) {
            val ipv6 = NativeNginxWire.sites(row.replace("127.0.0.1:", "[::1]:")).rows.single().targets.single()
            assertFalse(ipv6.valid("18084"))
            val intent = NginxFieldIntent("ni_$id", ipv6, "18085")
            assertEquals("[::1]:18085", intent.after)
            roundTrip(intent, "listenPort", "ListenPort")
        }
    }

    @Test fun localListenerSyntax() {
        for (host in listOf("10.0.0.1", "172.16.0.1", "172.31.255.1", "192.168.255.1", "[fd87:3::1]", "[fd00:0:1:2:3:4:5:6]"))
            assertTrue(NginxFieldTarget.validListener("$host:18084"))
        for (host in listOf("10.1", "10.02.0.1", "10.256.0.1", "10.+1.0.1", "172.15.0.1",
            "172.32.0.1", "192.169.1.1", "169.254.1.1", "203.0.113.1", "::1", "[::ffff:10.0.0.1]",
            "[fd87:3::1%0]", "[fd87:3:::1]", "[fd87:03::1]", "[FD87:3::1]", "fd87:3::1", "[fc00::1]",
            "[fe80::1]", "[2001:db8::1]", "[fd87:3:0:0:0:0:0:1]"))
            assertFalse(NginxFieldTarget.validListener("$host:18084"))
    }

    @Test fun jointReviewAndReceipt() = runTest {
        val actions = org.json.JSONArray(read)
        for (action in listOf("previewName", "previewPort", "previewNamePort"))
            actions.put(JSONObject().put("action", action).put("availability", "allowed").put("reasonCode", JSONObject.NULL))
        for (address in listOf("127.0.0.1", "[::1]", "10.90.0.2", "172.31.8.7", "192.168.2.7", "[fd87:3::1]")) {
            val payload = sites.replace(read, actions.toString()).replace("[::]:443", "$address:18084")
                .replace(""""names":[]""", """"names":[{"fieldRef":"nf_${"b".repeat(64)}","value":"one.test","isIncluded":false,"isInherited":false}]""")
            val site = NativeNginxWire.sites(payload).rows.single()
            assertTrue(site.allowNamePort)
            assertFalse(NativeNginxWire.sites(payload.replace("previewNamePort", "none")).rows.single().allowNamePort)
            val port = NginxPortEdit(site.targets.last(), "18085")
            val intent = NginxFieldIntent("ni_$id", site.targets.first(), "two.test", port)
            assertThrows(IllegalArgumentException::class.java) {
                intent.copy(portEdit = port.copy(target = port.target.copy(site = "ns_other"))).body()
            }
            roundTrip(intent, "serverName", "ServerName")
        }
    }

    private suspend fun roundTrip(intent: NginxFieldIntent, kind: String, label: String) {
        val operation = "12345678-1234-1234-1234-123456789abc"
        val expires = java.time.Instant.parse("2030-10-29T12:00:00Z")
        val review = "nr_" + expires.epochSecond.toString(16).padStart(16,'0') + id
        val extra = intent.portEdit?.let {
            """,{"field":"ListenPort","redacted":false,"before":"${it.target.before}","after":"${it.after}"}"""
        } ?: ""
        val diff = """{"reviewId":"$review","expectedRevision":"$id","expiresAtUtc":"$expires","firstLine":2,"lastLine":2,
            "requiresReload":true,"differences":[{"field":"$label","redacted":false,
            "before":"${intent.target.before}","after":"${intent.after}"}$extra]}"""
        val receipt = """{"operationId":"$operation","outcome":"verified","stage":"Verified","switched":true,
            "validationPassed":true,"reloadConfirmed":true,"probePassed":true,"refreshRequired":true}"""
        val requests = mutableListOf<Pair<String,String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val path = exchange.requestURI.toString()
            requests += "${exchange.requestMethod} $path ${exchange.requestHeaders.getFirst("Authorization")}" to
                exchange.requestBody.readBytes().decodeToString()
            val bytes = (if (path.endsWith("/preview")) diff else receipt).toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val url = "http://127.0.0.1:${server.address.port}"
            val plan = (api.previewNativeField(url, "test", intent) as ApiResult.Success).value
            val result = (api.applyNativeField(url, "test", plan, operation) as ApiResult.Success).value
            assertEquals(result, (api.nativeFieldReceipt(url,"test",operation) as ApiResult.Success).value)
            assertFalse(result.pending)
            val path = "$root/ni_$id/sites"
            assertEquals(listOf("POST $path/preview Bearer test", "POST $path Bearer test",
                "GET $root/operations/$operation Bearer test"), requests.map { it.first })
            val applied = JSONObject(requests[1].second)
            assertEquals(review, applied.getString("reviewId"))
            assertEquals(JSONObject(requests[0].second).toString(), applied.getJSONObject("intent").toString())
            val field = applied.getJSONObject("intent").getJSONArray("changes").getJSONObject(0)
            intent.portEdit?.let { port ->
                val changes = applied.getJSONObject("intent").getJSONArray("changes")
                assertEquals(2, changes.length())
                assertEquals("listenPort", changes.getJSONObject(1).getString("kind"))
                assertEquals(port.target.field, changes.getJSONObject(1).getString("fieldRef"))
                assertEquals(18085, changes.getJSONObject(1).getInt("port"))
                for (invalid in listOf(diff.replace(extra, ""), diff.replace(port.after, "127.0.0.1:9999"),
                    diff.replace(port.after, "10.90.0.3:18085"),
                    diff.replace("ListenPort", "ServerName"))) {
                    assertThrows(IllegalArgumentException::class.java) { NativeNginxWire.review(intent, invalid) }
                }
            }
            assertEquals(kind, field.getString("kind"))
            assertEquals(intent.target.field, field.getString("fieldRef"))
            if (kind == "certificate") {
                assertEquals("alternate", field.getString("certificateSlot"))
                assertEquals(3, field.length())
            }
            if (kind == "listenPort") {
                assertEquals(18085, field.get("port"))
                assertEquals(3, field.length())
                if (intent.after.startsWith("[::1]:")) {
                    assertThrows(IllegalArgumentException::class.java) {
                        NativeNginxWire.review(intent, diff.replace(intent.after, "127.0.0.1:18085"))
                    }
                }
                assertFalse(field.has("name"))
            }
            assertTrue(requests[2].second.isEmpty())
            assertThrows(IllegalArgumentException::class.java) { NativeNginxWire.review(intent, diff.replace(intent.after, "bad.example")) }
            assertThrows(IllegalArgumentException::class.java) { NativeNginxWire.receipt(operation, receipt.replace("true", "false")) }
        } finally { server.stop(0) }
    }
}
