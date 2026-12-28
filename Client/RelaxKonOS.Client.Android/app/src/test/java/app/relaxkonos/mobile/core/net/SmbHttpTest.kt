package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class SmbHttpTest {
    @Test fun `creation uses one directory lookup and never posts a raw share`() = runTest {
        val parent = "sc_" + "p".repeat(118)
        val directory = "sd_" + "s".repeat(90)
        val revision = "B".repeat(64)
        val key = "sr_" + "x".repeat(43)
        val id = "11111111-1111-1111-1111-111111111111"
        val expires = "2099-01-01T00:00:00+00:00"
        val draft = SmbShareRequest("team", "D:/private", null, true, true, false,
            listOf(SmbPermission("S-1-5-32-544", SmbAccess.Read)))
        val context = """{"parentRef":"$parent","directoryRef":"$directory","expectedRevision":"$revision","expiresAtUtc":"$expires"}"""
        val differences = listOf("name" to draft.name, "directory" to draft.path, "description" to "",
            "readOnly" to "true", "enabled" to "true", "guestAllowed" to "false", "grant" to "S-1-5-32-544:read")
            .joinToString { (field, value) -> JSONObject().put("field", field).put("after", value).toString() }
        val preview = """{"reviewId":"$key","expiresAtUtc":"$expires","differences":[$differences],"reloadRequired":false,"accessMayChange":true,"directoryPreserved":true,"blockers":[],"apply":{"action":"apply","availability":"requiresConfirmation","reasonCode":"host_elevation"}}"""
        val receipt = """{"operationId":"$id","stage":"configurationOnly","nativeCommitted":true,"ledgerState":"recorded","auditState":"recorded","verificationState":"configurationOnly","reobserve":true,"recoveryObservation":"none"}"""
        val requests = mutableListOf<Pair<String, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += exchange.requestMethod + " " + exchange.requestURI.path to exchange.requestBody.readBytes().decodeToString()
            val bytes = listOf(context, preview, receipt)[requests.lastIndex].toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val url = "http://127.0.0.1:${server.address.port}"
            val scope = (api.smbCreationContext(url, "token", draft.name, draft.path) as ApiResult.Success).value
            val intent = SmbCreationIntent(scope, draft)
            val review = (api.smbPreviewCreation(url, "token", intent) as ApiResult.Success).value
            assertTrue(review.applicable())
            assertTrue(runCatching { SmbCreationReview.read(preview.replace("544:read", "544:readWrite"), intent) }.isFailure)
            assertTrue(api.smbApplyCreation(url, "token", id, review) is ApiResult.Success)
            assertEquals(listOf("creation-context", "preview", "apply").map { "POST " + SmbRoutes.ROOT + "/shares/" + it },
                requests.map { it.first })
            assertEquals(draft.path, JSONObject(requests.first().second).getString("path"))
            assertTrue(requests.drop(1).none { it.second.contains("private") })
            val submitted = JSONObject(requests.last().second)
            assertEquals(key, submitted.getString("reviewId"))
            assertEquals(id, submitted.getString("operationId"))
            assertEquals(directory, submitted.getJSONObject("intent").getJSONObject("creation").getString("directoryRef"))
        } finally { server.stop(0) }
    }

    @Test fun `permission routes carry only SID deltas and validated dual revisions`() = runTest {
        val ref = "sh_" + "a".repeat(118)
        val sid = "S-1-5-32-544"
        val share = SmbShare("private-id", "name", "/private/path", null, true, true, false,
            listOf(SmbPermission(sid, SmbAccess.Read)), true, false, ref, "A".repeat(64), "recorded",
            canEdit = true, permissionsReadable = true, providerId = "windows.netshare")
        val acl = SmbAcl("present", false, false)
        val details = SmbPermissionDetails(ref, "complete", acl, acl, null, null, "B".repeat(64))
        val added = SmbPermission("S-1-5-32-545", SmbAccess.ReadWrite)
        val intent = SmbPermissionIntent.from(share, details, listOf(added))
        assertTrue(runCatching { SmbPermissionIntent.from(share, details, listOf(added, added)) }.isFailure)
        assertTrue(runCatching { SmbPermissionIntent.from(share, details.copy(directoryAcl = null), listOf(added)) }.isFailure)
        assertTrue(runCatching { SmbPermissionIntent.from(share, details, share.permissions) }.isFailure)
        val key = "sp_" + "R".repeat(43)
        val id = "11111111-1111-1111-1111-111111111111"
        val requests = mutableListOf<Pair<String, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            val body = exchange.requestBody.readBytes().decodeToString()
            requests += exchange.requestMethod + " " + exchange.requestURI.path to body
            val response = if (exchange.requestURI.path.endsWith("/preview"))
                """{"reviewId":"$key","expiresAtUtc":"2099-01-01T00:00:00Z","intent":$body,"apply":{"action":"apply","availability":"requiresConfirmation","reasonCode":"host_elevation"}}"""
            else """{"operationId":"$id","stage":"configurationOnly","nativeCommitted":true,"ledgerState":"recorded","auditState":"recorded","verificationState":"configurationOnly","reobserve":true,"recoveryObservation":"none"}"""
            val bytes = response.toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val url = "http://127.0.0.1:${server.address.port}"
            val review = (api.smbPreviewPermissions(url, "token", intent) as ApiResult.Success).value
            assertTrue(review.applicable())
            assertTrue(api.smbApplyPermissions(url, "token", id, review) is ApiResult.Success)
            val route = "POST " + SmbRoutes.permissions(ref)
            assertEquals(listOf("$route/preview", "$route/apply"), requests.map { it.first })
            assertTrue(requests.none { it.second.contains("private") || it.second.contains("directoryAcl") })
            val body = JSONObject(requests.last().second)
            assertEquals(key, body.getString("reviewId"))
            assertEquals(id, body.getString("operationId"))
            val changes = body.getJSONObject("intent").getJSONArray("changes")
            assertEquals(2, changes.length())
            assertTrue(changes.getJSONObject(0).isNull("after"))
            assertEquals("readWrite", changes.getJSONObject(1).getString("after"))
        } finally { server.stop(0) }
    }

    @Test fun `review and apply send only edited fields and operation lookup is read only`() = runTest {
        val share = SmbShare("legacy-id", "external", "/private/team", "old", false, true, false,
            emptyList(), false, false, "sh_" + "a".repeat(118), "revision", "noRecord",
            diskFlags = SmbDiskFlags(false, true, null), providerId = "samba.disk")
        val patch = SmbPatch(share, null, true)
        val key = "sr_" + "x".repeat(43)
        val id = "11111111-1111-1111-1111-111111111111"
        val preview = """{"reviewId":"$key","expiresAtUtc":"2099-01-01T00:00:00+00:00","differences":[{"field":"readOnly","before":"false","after":"true"}],"reloadRequired":true,"accessMayChange":true,"directoryPreserved":true,"blockers":[],"apply":{"action":"apply","availability":"requiresConfirmation","reasonCode":"host_elevation"}}"""
        val receipt = """{"operationId":"$id","stage":"verified","nativeCommitted":true,"ledgerState":"notRequired","auditState":"recorded","verificationState":"verified","reobserve":true,"recoveryObservation":"none"}"""
        val approved = share.copy(removalOffered = true, diskFlags = SmbDiskFlags(false, true, false))
        val removal = SmbPatch(approved, null, null, removeDefinition = true)
        assertTrue(runCatching { SmbPatch(share, null, null, true) }.isFailure)
        assertTrue(runCatching { removal.copy(description = "mixed") }.isFailure)
        assertTrue(runCatching { removal.copy(target = approved.copy(providerId = "windows.netshare")) }.isFailure)
        val diff = JSONObject(preview).apply {
            getJSONArray("differences").getJSONObject(0).put("field", "definition")
                .put("before", approved.name).put("after", JSONObject.NULL)
        }
        val reviewedRemoval = SmbPatchWire.review(diff.toString(), removal)
        assertTrue(reviewedRemoval.applicable())
        val encoded = JSONObject(reviewedRemoval.body(id).toByteArray().decodeToString()).getJSONObject("intent")
        assertEquals(3, encoded.length())
        assertEquals("removeDefinition", encoded.getString("kind"))
        assertFalse(encoded.has("patch"))
        assertTrue(runCatching { SmbPatchWire.review(preview, removal) }.isFailure)
        assertTrue(runCatching { SmbPatchWire.review(diff.toString().replace("external","other"), removal) }.isFailure)
        assertTrue(runCatching { SmbPatchWire.review(preview.replace("readOnly", "path"), patch) }.isFailure)
        assertTrue(runCatching { SmbPatchWire.review(preview.replace("host_elevation", "other"), patch) }.isFailure)
        assertTrue(runCatching { SmbPatchWire.receipt(receipt.replace(id, id.replace('1', '2')), id) }.isFailure)
        assertFalse(SmbPatchWire.receipt(receipt.replace("recorded", "failed"), id).resolved)
        assertTrue(runCatching { SmbPatch(share.copy(providerId = "windows.netshare"), null, true) }.isFailure)
        val requests = mutableListOf<Pair<String, String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += exchange.requestMethod + " " + exchange.requestURI.path to exchange.requestBody.readBytes().decodeToString()
            val bytes = (if (exchange.requestURI.path.endsWith("/preview")) preview else receipt).toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong())
            exchange.responseBody.use { it.write(bytes) }
            exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test")
            val url = "http://127.0.0.1:${server.address.port}"
            val review = (api.smbPreviewPatch(url, "token", patch) as ApiResult.Success).value
            assertTrue(review.applicable())
            val result = (api.smbApplyPatch(url, "token", id, review) as ApiResult.Success).value
            assertTrue(result.resolved)
            assertEquals(ApiResult.Success(result), api.smbPatchOperation(url, "token", id))
            val root = SmbRoutes.ROOT
            assertEquals(listOf("POST $root/shares/preview", "POST $root/shares/apply", "GET $root/operations/$id"),
                requests.map { it.first })
            val intent = JSONObject(requests.first().second)
            assertEquals(4, intent.length())
            assertEquals(share.shareRef, intent.getString("shareRef"))
            assertEquals("revision", intent.getString("expectedRevision"))
            assertEquals("patch", intent.getString("kind"))
            assertEquals(1, intent.getJSONObject("patch").length())
            assertTrue(intent.getJSONObject("patch").getBoolean("readOnly"))
            val apply = JSONObject(requests[1].second)
            assertEquals(3, apply.length())
            assertEquals(key, apply.getString("reviewId"))
            assertEquals(id, apply.getString("operationId"))
            assertEquals(intent.toString(), apply.getJSONObject("intent").toString())
            assertEquals("", requests.last().second)
        } finally { server.stop(0) }
    }

    @Test fun `all synchronous changes use current routes without invented idempotency headers`() = runTest {
        val requests = mutableListOf<List<String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            requests += listOf(exchange.requestMethod, exchange.requestURI.toString(), exchange.requestBody.readBytes().decodeToString(),
                exchange.requestHeaders.getFirst("Authorization"), exchange.requestHeaders.getFirst("Idempotency-Key").orEmpty())
            val bytes = """{"operationId":"11111111-1111-1111-1111-111111111111","succeeded":true,"problemCode":null,"configurationOnly":false}""".toByteArray()
            exchange.sendResponseHeaders(200, bytes.size.toLong()); exchange.responseBody.use { it.write(bytes) }; exchange.close()
        }
        server.start()
        try {
            val api = RelaxKonApi("test", "test"); val url = "http://127.0.0.1:${server.address.port}"
            val changes = listOf(SmbChange(SmbChangeKind.Start), SmbChange(SmbChangeKind.Stop), SmbChange(SmbChangeKind.Restart),
                SmbChange(SmbChangeKind.EnableUser, "alice"),
                SmbChange(SmbChangeKind.DisableUser, "alice"), SmbChange(SmbChangeKind.Password, "alice"))
            changes.forEach { assertTrue(api.smbChange(url, "token", it, "private-secret".toCharArray()) is ApiResult.Success) }
            assertEquals(listOf("POST", "POST", "POST", "POST", "POST", "PUT"), requests.map { it[0] })
            assertEquals(listOf("start", "stop", "restart", "users/alice/enable", "users/alice/disable", "users/alice/password"), requests.map { it[1].removePrefix(SmbRoutes.ROOT + "/") })
            assertTrue(requests.all { it[3] == "Bearer token" && it[4].isEmpty() })
            assertEquals("private-secret", JSONObject(requests.last()[2]).getString("password"))
            assertTrue(requests.take(5).none { it[2].contains("private-secret") })
            assertTrue(requests[4][2].isEmpty())
        } finally { server.stop(0) }
    }
}
