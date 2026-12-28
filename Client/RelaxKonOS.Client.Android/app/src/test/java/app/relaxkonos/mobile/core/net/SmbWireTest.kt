package app.relaxkonos.mobile.core.net

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class SmbWireTest {
    @Test fun `compensation resolves only after verification and accounting`() {
        val restored = SmbPatchReceipt("id", "compensated", true, "recorded", "recorded", "verified", "none")
        assertTrue(restored.resolved)
        assertFalse(restored.copy(committed = null).resolved)
        assertFalse(restored.copy(verification = "unknown").resolved)
        assertFalse(restored.copy(ledger = "pending").resolved)
        assertFalse(restored.copy(audit = "failed").resolved)
    }

    @Test fun `native enumeration and creation require separate boolean fields`() {
        val payload = JSONObject("""{"supported":true,"installSupported":false,"sambaCredentialsSupported":false,"windowsShareSecuritySupported":false,"nativeSharesSupported":true,"shareCreationSupported":false,"configurationValidationSupported":false,"sharePermissionReadSupported":false,"sharePermissionChangeSupported":false,"shareRemovalSupported":false,"serviceControlSupported":false,"problemCode":null}""")
        val caps = SmbWire.capabilities(payload.toString())
        assertTrue(caps.nativeSharesSupported)
        assertFalse(caps.shareCreationSupported)
        payload.put("shareCreationSupported", "true")
        assertTrue(runCatching { SmbWire.capabilities(payload.toString()) }.isFailure)
        payload.remove("shareCreationSupported")
        assertTrue(runCatching { SmbWire.capabilities(payload.toString()) }.isFailure)
    }

    @Test fun `synchronous SMB receipts explicitly distinguish disk only changes`() {
        val payload = """{"operationId":"11111111-1111-1111-1111-111111111111","succeeded":true,"problemCode":null,"configurationOnly":true}"""
        assertTrue(SmbWire.receipt(payload).configurationOnly)
        assertTrue(runCatching { SmbWire.receipt(payload.replace("configurationOnly", "missing")) }.isFailure)
        assertTrue(runCatching { SmbWire.receipt(payload.replaceFirst("true", "false")) }.isFailure)
    }
    private fun observation(value: String, summary: String = "complete") =
        """{"summary":{"outcome":"$summary","observedAtUtc":"2026-12-16T00:00:00Z","sources":[{"sourceId":"windows.netshare","status":"succeeded","issues":[]}]},"items":[$value]}"""
    private fun row(value: String) =
        """{"resource":{"providerId":"windows.netshare","origin":"windows.netshare","resourceKey":"sh_${"a".repeat(118)}","revision":"r1","value":$value,"actions":[{"action":"edit","availability":"requiresConfirmation","reasonCode":"host_elevation"}]},"ownership":"recorded","sharePermissionsReadable":true}"""
    private val share = """{"id":"共有 A/../b","name":"共有 A","path":"/srv/data","description":null,"readOnly":true,"enabled":false,"guestAllowed":false,"permissions":[{"principal":"alice","access":"readWrite"}],"managed":false,"drifted":true}"""
    @Test fun `permission summary binds the requested share and keeps absent empty and unknown ACLs distinct`() {
        val ref = "sh_" + "b".repeat(118)
        assertEquals(SmbRoutes.ROOT + "/shares/$ref/permissions", SmbRoutes.permissions(ref))
        assertTrue(runCatching { SmbRoutes.permissions("path/../name") }.isFailure)
        val json = JSONObject(observation("")).apply {
            remove("items")
            put("shareRef", ref)
            put("shareAcl", JSONObject("""{"kind":"empty","hasDeny":false,"hasInherited":false}"""))
            put("directoryAcl", JSONObject("""{"kind":"absent","hasDeny":false,"hasInherited":false}"""))
            put("configuration", JSONObject.NULL)
            put("unixDirectory", JSONObject.NULL)
            put("permissionRevision", "A".repeat(64))
            put("changePermissions", JSONObject("""{"action":"permissions.change","availability":"denied","reasonCode":"review_required"}"""))
        }
        fun parse() = SmbWire.permissions(json.toString(), ref)
        assertEquals("empty", parse().shareAcl?.kind)
        assertEquals("absent", parse().directoryAcl?.kind)
        assertTrue(runCatching { SmbWire.permissions(json.toString(), "sh_" + "c".repeat(118)) }.isFailure)
        json.put("directoryAcl", JSONObject.NULL)
        assertTrue(runCatching { parse() }.isFailure)
        json.put("shareAcl", JSONObject.NULL)
        json.put("permissionRevision", JSONObject.NULL)
        json.getJSONObject("changePermissions").put("availability", "unknown").put("reasonCode", "evidence_incomplete")
        json.getJSONObject("summary").put("outcome", "partial").getJSONArray("sources").put(
            JSONObject("""{"sourceId":"share.acl","status":"failed","issues":[{"sourceId":"share.acl","code":"unknown","retryable":true}]}"""))
        json.put("configuration", JSONObject("""{"readOnly":false,"guestAllowed":null}"""))
        json.put("unixDirectory", JSONObject("""{"mode":488,"hasAccessAcl":true,"hasDefaultAcl":false}"""))
        val partial = parse()
        assertNull(partial.shareAcl)
        assertEquals(SmbUnixDirectory(488, true, false), partial.unixDirectory)
        assertEquals(SmbDiskFlags(false, null, null), partial.configuration)
        json.getJSONObject("unixDirectory").put("mode", 4096)
        assertTrue(runCatching { parse() }.isFailure)
    }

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
        assertNull(complete.removalBlock)
        fun removal(status: String, reason: String): SmbRemovalBlock? {
            val json = JSONObject(payload)
            json.getJSONArray("items").getJSONObject(0).getJSONObject("resource").getJSONArray("actions")
                .put(JSONObject().put("action", "remove").put("availability", status).put("reasonCode", reason))
            return SmbWire.shares(json.toString()).items.single().removalBlock
        }
        assertEquals(SmbRemovalBlock.Identity, removal("denied", "creation_continuity_unverified"))
        assertEquals(SmbRemovalBlock.Evidence, removal("unknown", "evidence_incomplete"))
        assertNull(removal("unknown", "creation_continuity_unverified"))
        val removable = JSONObject(payload)
        removable.getJSONArray("items").getJSONObject(0).getJSONObject("resource").getJSONArray("actions")
            .put(JSONObject().put("action", "remove").put("availability", "requiresConfirmation")
                .put("reasonCode", "removal_review_required"))
        val offered = SmbWire.shares(removable.toString()).items.single()
        assertTrue(offered.removalOffered)
        assertFalse(offered.removalEligible) // Windows cannot use a Samba approval.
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
    @Test fun `creation submits only reviewed directory references and explicit policy`() {
        val context = SmbCreationContext("sc_" + "p".repeat(118), "B".repeat(64), "sd_" + "x".repeat(80), Long.MAX_VALUE)
        val draft = SmbShareRequest("team", "D:/private", null, false, true, false, listOf(SmbPermission("S-1-5-32-544", SmbAccess.ReadWrite)))
        val body = JSONObject(SmbCreationIntent(context, draft).body().toByteArray().decodeToString())
        assertFalse(body.toString().contains("private"))
        assertEquals(context.parent, body.getString("parentRef"))
        val policy = body.getJSONObject("creation")
        assertEquals(context.directory, policy.getString("directoryRef"))
        assertEquals("readWrite", policy.getJSONArray("permissions").getJSONObject(0).getString("access"))
        assertFalse(draft.copy(readOnly = true).validCreation)
        assertFalse(draft.copy(permissions = emptyList()).validCreation)
    }
}
