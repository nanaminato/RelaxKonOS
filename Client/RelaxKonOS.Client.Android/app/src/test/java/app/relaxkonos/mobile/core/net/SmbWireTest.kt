package app.relaxkonos.mobile.core.net

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class SmbWireTest {
    private fun observation(value: String, summary: String = "complete") =
        """{"summary":{"outcome":"$summary","observedAtUtc":"2026-12-16T00:00:00Z","sources":[{"sourceId":"windows.netshare","status":"succeeded","issues":[]}]},"items":[$value]}"""
    private fun row(value: String) =
        """{"resource":{"providerId":"windows.netshare","origin":"windows.netshare","resourceKey":"sh_${"a".repeat(118)}","revision":"r1","value":$value,"actions":[{"action":"edit","availability":"requiresConfirmation","reasonCode":"host_elevation"}]},"ownership":"recorded","sharePermissionsReadable":true}"""
    private val share = """{"id":"共有 A/../b","name":"共有 A","path":"/srv/data","description":null,"readOnly":true,"enabled":false,"guestAllowed":false,"permissions":[{"principal":"alice","access":"readWrite"}],"managed":false,"drifted":true}"""
    @Test fun `current camelCase contracts preserve ownership drift and permissions`() {
        val value = SmbWire.shares(observation(row(share))).items.single()
        assertFalse(value.managed); assertTrue(value.drifted); assertEquals(SmbAccess.ReadWrite, value.permissions.single().access)
        assertTrue(value.readOnly); assertFalse(value.enabled); assertNull(value.description)
        val status = SmbWire.status("""{"protocol":"smb","state":"running","version":null,"serviceActive":true,"port445Listening":false,"healthProblemCode":"file-services.smb.port_unavailable"}""")
        assertTrue(status.serviceActive); assertFalse(status.port445Listening)
        assertEquals(SmbRuntimeState.Running, status.state)
    }
    @Test fun `partial observation retains rows without enabling edits`() {
        val writable = JSONObject(share).put("managed", true).put("drifted", false).toString()
        val payload = observation(row(writable))
        val complete = SmbWire.shares(payload).items.single()
        assertTrue(complete.canEdit)
        assertFalse(complete.canRemove)
        val partial = payload.replace("complete", "partial").replace("[]",
            """[{"sourceId":"windows.netshare","code":"enumeration_incomplete","retryable":true}]""")
        assertFalse(SmbWire.shares(partial).items.single().canEdit)
        assertTrue(runCatching { SmbWire.shares(payload.replace("requiresConfirmation", "other")) }.isFailure)
        assertTrue(runCatching { SmbWire.shares(payload.replace("windows.netshare", "")) }.isFailure)
    }
    @Test fun `opaque Windows share names stay one encoded route segment`() {
        assertEquals(SmbRoutes.ROOT + "/shares/%E5%85%B1%E6%9C%89%20A%2F..%2Fb", SmbRoutes.share("共有 A/../b"))
        assertEquals(SmbRoutes.ROOT + "/users/alice%40host/password", SmbRoutes.route(SmbChange(SmbChangeKind.Password, "alice@host")))
        assertTrue(runCatching { SmbRoutes.share("bad\nname") }.isFailure)
    }
    @Test fun `invalid or ambiguous reads never become empty verified facts`() {
        assertTrue(runCatching { SmbWire.shares(observation(row(share) + "," + row(share))) }.isFailure)
        assertTrue(runCatching { SmbWire.shares(observation(row(share)).replace("readWrite", "ReadWrite")) }.isFailure)
        assertTrue(runCatching { SmbWire.shares("{}") }.isFailure)
        assertTrue(runCatching { SmbWire.status("""{"protocol":"smb","state":"Running"}""") }.isFailure)
        assertTrue(runCatching { SmbWire.receipt("""{"operationId":"random","succeeded":true,"problemCode":null}""") }.isFailure)
        assertTrue(runCatching { SmbWire.users("""[{"username":"alice","enabled":true,"eligible":true},{"username":"alice","enabled":false,"eligible":true}]""") }.isFailure)
        assertTrue(runCatching { SmbWire.shares("[]") }.isFailure)
        assertTrue(runCatching { SmbWire.shares(observation("", "partial")) }.isFailure)
        assertTrue(SmbWire.shares(observation("")).items.isEmpty())
    }
    @Test fun `replacement includes every share field and current access spelling`() {
        val body = JSONObject(SmbShareRequest("共有", "/srv/data", null, true, false, true, listOf(SmbPermission("alice", SmbAccess.ReadWrite))).body().toByteArray().decodeToString())
        assertTrue(body.isNull("description")); assertTrue(body.getBoolean("guestAllowed"))
        assertTrue(body.getBoolean("readOnly")); assertFalse(body.getBoolean("enabled"))
        assertEquals("readWrite", body.getJSONArray("permissions").getJSONObject(0).getString("access"))
    }
}
