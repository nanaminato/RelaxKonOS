package app.relaxkonos.mobile.data

import org.json.JSONObject

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class ProxyServerRepositoryTest {
    private class IndexStorage : OperationIndexStorage {
        var bytes: ByteArray? = null
        override fun read() = bytes
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }

    private val gateway = FakeGateway()
    private val session = AuthSession(gateway)
    private val index = OperationIndex(IndexStorage())
    private val repository = ProxyServerRepository(gateway, session, index)

    private suspend fun signIn(capabilities: Set<String> = setOf(ServerCapabilities.PROXY_SERVER)): SessionState.Active {
        val login = loginSession().let { it.copy(server = it.server.copy(capabilities = capabilities, privilegedOperations = true)) }
        gateway.onLogin = { _, _, _ -> ApiResult.Success(login) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), "alice", "pw".toCharArray()) {}
        return session.state.value as SessionState.Active
    }

    @Test fun `snapshot keeps every fact the workspace renders`() {
        val snapshot = ProxyServerWire.snapshot(SNAPSHOT_JSON)
        assertEquals(7, snapshot.configuration.revision)
        assertEquals(2L, snapshot.publishedRevision)
        assertNull(snapshot.previousRevision)
        assertEquals(ProxyServerProtocol.VlessReality, snapshot.configuration.inbounds.single().protocol)
        assertEquals(443, snapshot.configuration.inbounds.single().publicPort)
        assertEquals(ProxyServerCredentialKind.Uuid, snapshot.capabilities.protocols.single().credentialKind)
        assertEquals(1, snapshot.credentials.single().inboundIds.size)
        assertEquals(1_799_971_200_000L, snapshot.credentials.single().expiresAtMillis)
        assertTrue(snapshot.status.running)
        assertFalse(snapshot.status.applied)
        // A server that cannot report boot state sends null; the field must not collapse into false.
        assertNull(snapshot.status.bootEnabled)
        assertTrue(snapshot.subscriptions.single().revoked)
    }

    @Test fun `publishing records the accepted operation so it stays reachable`() = runTest {
        val owner = signIn()
        val keys = mutableListOf<String>()
        gateway.onProxyServerApply = { key -> keys += key; ApiResult.Success(OPERATION_ID) }
        gateway.onProxyServerOperation = { id ->
            assertEquals(OPERATION_ID, id)
            ApiResult.Success(ProxyWire.operation(OPERATION_JSON))
        }
        val result = repository.publish(owner)
        assertTrue(result is ApiResult.Success)
        assertEquals(ProxyOperationState.Succeeded, (result as ApiResult.Success).value.state)
        assertEquals(1, keys.size)
        // The key is generated per submission and never reused across operations.
        assertNotEquals("", keys.single())
        assertEquals(OPERATION_ID, index.forOwner(owner).single { it.domain == OperationDomain.ProxyServer }.operationId)
    }

    @Test fun retirementChecksExactRevisionExpiryCountAndReceipt() {
        val plan = "uplan-" + "a".repeat(32)
        val json = JSONObject().put("planId", plan).put("configurationRevision", 7).put("retainedReceiptCount", 3)
            .put("expiresUnixSeconds", java.time.Instant.now().plusSeconds(90).epochSecond)
            .put("proof", "A".repeat(64)).put("generation", "B".repeat(64))
        val handoff = InboundUninstallWire.review(json.toString(), InboundLedgerTarget(7))
        assertEquals(3, handoff.retainedReceipts)
        assertFalse(handoff.toString().contains(plan))
        assertTrue(runCatching { InboundUninstallWire.review(json.toString(), InboundLedgerTarget(8)) }.isFailure)
        val token = "inr-" + "a".repeat(32) + "-" + "b".repeat(64)
        val output = JSONObject().put("planId", plan).put("authorizationId", token)
            .put("expiresAt", handoff.expiry.minusSeconds(5).toString())
        val grant = InboundUninstallWire.grant(output.toString(), handoff)
        assertEquals(token, grant.id)
        assertFalse(grant.toString().contains(token))
        for ((field, value) in listOf("authorizationId" to token.replace('a', 'c'),
            "authorizationId" to token.replace("inr-", "ind-"), "planId" to "wrong",
            "expiresAt" to handoff.expiry.plusSeconds(1).toString(), "extra" to true)) {
            val changed = JSONObject(output.toString()).put(field, value)
            assertTrue(runCatching { InboundUninstallWire.grant(changed.toString(), handoff) }.isFailure)
        }
        val review = InboundRetirementWire.review(json.toString(), 7)
        assertFalse(review.toString().contains(plan))
        assertTrue(runCatching { InboundRetirementWire.review(json.toString(), 8) }.isFailure)
        for ((field, value) in listOf("planId" to "wrong", "retainedReceiptCount" to -1,
            "proof" to "bad", "generation" to "bad", "expiresUnixSeconds" to 0, "extra" to true)) {
            val altered = JSONObject(json.toString()).put(field, value)
            assertTrue(runCatching { InboundRetirementWire.review(altered.toString(), 7) }.isFailure)
        }
        val receipt = JSONObject().put("planId", plan).put("configurationRevision", 8).put("retainedReceiptCount", 3)
        InboundRetirementWire.receipt(receipt.toString(), review)
        for ((field, value) in listOf("planId" to "wrong", "configurationRevision" to 7, "retainedReceiptCount" to 4)) {
            val altered = JSONObject(receipt.toString()).put(field, value)
            assertTrue(runCatching { InboundRetirementWire.receipt(altered.toString(), review) }.isFailure)
        }
    }

    @Test fun draftReviewBindsConfigurationCertificateAndKeyDisclosure() {
        val id = java.util.UUID.randomUUID().toString()
        val row = ProxyServerInbound(id, "Old", ProxyServerProtocol.VlessReality, "127.0.0.1", 24443, "example.com",
            443, "example.com", null, "example.com", 443, "/proxy", false)
        val target = InboundDraftTarget(row, 2)
        val expiry = java.time.Instant.now().plusSeconds(120)
        val plan = "uplan-" + "a".repeat(32)
        val json = org.json.JSONObject().put("draftId", id).put("name", row.name).put("configurationRevision", 2)
            .put("certificateId", org.json.JSONObject.NULL).put("removesKey", true).put("removalRevision", "B".repeat(64))
            .put("planId", plan).put("proof", "C".repeat(64)).put("expiresUnixSeconds", expiry.epochSecond)
        val review = InboundUninstallWire.review(json.toString(), target)
        assertTrue(review.removesKey)
        assertEquals(ProxyServerRoutes.DRAFTS + "/" + id, review.target.itemRoute)
        for (changed in listOf(target.copy(revision = 3), target.copy(draft = row.copy(enabled = true)),
            target.copy(draft = row.copy(certificateId = id)), target.copy(draft = row.copy(name = "Other")))) {
            assertTrue(runCatching { InboundUninstallWire.review(json.toString(), changed) }.isFailure)
        }
        assertTrue(runCatching { InboundUninstallWire.review(json.put("removesKey", false).toString(), target) }.isFailure)
        val key = "ind-" + id.replace("-", "") + "-" + "3".repeat(64)
        val grant = org.json.JSONObject().put("draftId", id).put("authorizationId", key)
            .put("expiresAt", expiry.minusSeconds(5).toString()).put("planId", plan)
        assertEquals(key, InboundUninstallWire.grant(grant.toString(), review).id)
        assertTrue(runCatching { InboundUninstallWire.grant(grant.toString().replace("ind-", "ins-"), review) }.isFailure)
    }

    @Test fun subscriptionHandoffRejectsPrincipalCodeOrChangedCredential() {
        val item = ProxyServerSubscription(java.util.UUID.randomUUID().toString(), java.util.UUID.randomUUID().toString(),
            listOf("uri"), 1, null, true, "A".repeat(64))
        val plan = "uplan-" + "a".repeat(32)
        val expires = java.time.Instant.now().plusSeconds(180)
        val json = org.json.JSONObject().put("planId", plan).put("subscriptionId", item.id).put("credentialId", item.credentialId)
            .put("removalRevision", item.removalRevision)
            .put("proof", "C".repeat(64)).put("expiresUnixSeconds", expires.epochSecond)
        val review = InboundUninstallWire.review(json.toString(), item)
        assertEquals(ProxyServerRoutes.subscription(item.id), review.target.itemRoute)
        for (changed in listOf(item.copy(credentialId = item.id), item.copy(revoked = false), item.copy(removalRevision = ""))) {
            assertTrue(runCatching { InboundUninstallWire.review(json.toString(), changed) }.isFailure)
        }
        val key = "ins-" + item.id.replace("-", "") + "-" + "b".repeat(64)
        val output = org.json.JSONObject().put("planId", plan).put("subscriptionId", item.id)
            .put("expiresAt", expires.minusSeconds(5).toString()).put("authorizationId", key)
        assertEquals(key, InboundUninstallWire.grant(output.toString(), review).id)
        assertTrue(runCatching { InboundUninstallWire.grant(output.toString().replace("ins-", "inp-"), review) }.isFailure)
    }

    @Test fun principalHandoffRejectsCredentialCodeOrChangedOwner() {
        val item = ProxyServerWire.snapshot(SNAPSHOT_JSON).principals.single().copy(credentialCount = 0)
        val plan = "uplan-" + "a".repeat(32)
        val expires = java.time.Instant.now().plusSeconds(180)
        val json = org.json.JSONObject().put("planId", plan).put("principalId", item.id).put("displayName", item.displayName)
            .put("relaxKonOSUserId", org.json.JSONObject.NULL).put("removalRevision", item.removalRevision)
            .put("proof", "C".repeat(64)).put("expiresUnixSeconds", expires.epochSecond)
        val review = InboundUninstallWire.review(json.toString(), item)
        assertEquals(ProxyServerRoutes.principal(item.id), review.target.itemRoute)
        for (changed in listOf(item.copy(userId = "other"), item.copy(credentialCount = 1), item.copy(removalRevision = ""))) {
            assertTrue(runCatching { InboundUninstallWire.review(json.toString(), changed) }.isFailure)
        }
        val key = "inp-" + item.id.replace("-", "") + "-" + "b".repeat(64)
        val output = org.json.JSONObject().put("planId", plan).put("principalId", item.id)
            .put("expiresAt", expires.minusSeconds(5).toString()).put("authorizationId", key)
        assertEquals(key, InboundUninstallWire.grant(output.toString(), review).id)
        assertTrue(runCatching { InboundUninstallWire.grant(output.toString().replace("inp-", "inc-"), review) }.isFailure)
    }

    @Test fun inboundHandoffBindsCredentialAndNeverPrintsGrant() {
        val item = ProxyServerWire.snapshot(SNAPSHOT_JSON).credentials.single().copy(enabled = false, applied = false)
        val plan = "uplan-" + "a".repeat(32)
        val expires = java.time.Instant.now().plusSeconds(180)
        val json = org.json.JSONObject().put("planId", plan).put("credentialId", item.id).put("name", item.name)
            .put("removalRevision", item.removalRevision).put("proof", "C".repeat(64)).put("expiresUnixSeconds", expires.epochSecond)
        val review = InboundUninstallWire.review(json.toString(), item)
        assertFalse(review.toString().contains(plan))
        assertTrue(runCatching { InboundUninstallWire.review(json.toString(), item.copy(enabled = true)) }.isFailure)
        assertTrue(runCatching { InboundUninstallWire.review(json.toString(), item.copy(removalRevision = "D".repeat(64))) }.isFailure)
        val request = org.json.JSONObject(review.request().toByteArray().decodeToString())
        assertTrue(request.getBoolean("confirmed"))
        assertEquals(plan, request.getJSONObject("review").getString("planId"))
        val key = "inc-" + item.id.replace("-", "") + "-" + "b".repeat(64)
        val output = org.json.JSONObject().put("planId", plan).put("credentialId", item.id)
            .put("expiresAt", expires.minusSeconds(5).toString()).put("authorizationId", key)
        val grant = InboundUninstallWire.grant(output.toString(), review)
        assertEquals(key, grant.id)
        assertFalse(grant.toString().contains(key))
        assertTrue(runCatching { InboundUninstallWire.grant(output.put("planId", "wrong").toString(), review) }.isFailure)
    }

    @Test fun reviewedPrincipalRemoval() = runTest {
        val owner = signIn()
        val item = ProxyServerWire.snapshot(SNAPSHOT_JSON).principals.single()
        assertEquals("B".repeat(64), item.removalRevision)
        assertTrue(runCatching { ProxyServerWire.snapshot(SNAPSHOT_JSON.replace("B".repeat(64), "invalid")) }.isFailure)
        gateway.onProxyServerDeletePrincipal = { id, request, key ->
            assertEquals(PRINCIPAL_ID, id)
            assertTrue(key.isNotBlank())
            assertEquals(item.removalRevision, request.expectedRevision)
            ApiResult.Problem(409, "proxy_server.principal_has_credentials", "trace")
        }
        val result = repository.deletePrincipal(owner, item.id, DeleteProxyServerRecord(item.removalRevision))
        assertEquals("proxy_server.principal_has_credentials", (result as ApiResult.Problem).code)
    }

    @Test fun reviewedCredentialRemoval() = runTest {
        val owner = signIn()
        val reviewed = ProxyServerWire.snapshot(SNAPSHOT_JSON).credentials.single()
        assertEquals(0, reviewed.subscriptionsToRevoke)
        assertEquals("A".repeat(64), reviewed.removalRevision)
        for (invalid in listOf("removalRevision", "subscriptionsToRevoke", "A".repeat(64))) {
            assertTrue(runCatching { ProxyServerWire.snapshot(SNAPSHOT_JSON.replace(invalid, "bad")) }.isFailure)
        }
        gateway.onProxyServerDeleteCredential = { id, request, key ->
            assertEquals(CREDENTIAL_ID, id)
            assertTrue(key.isNotBlank())
            val body = org.json.JSONObject(request.body().toByteArray().decodeToString())
            assertTrue(body.getBoolean("confirmed"))
            assertEquals(reviewed.removalRevision, body.getString("expectedRevision"))
            ApiResult.Problem(409, "proxy_server.credential_changed", "trace")
        }
        val result = repository.deleteCredential(owner, reviewed.id, DeleteProxyServerRecord(reviewed.removalRevision))
        assertEquals("proxy_server.credential_changed", (result as ApiResult.Problem).code)
    }

    @Test fun `a failed submission records nothing and reports the problem`() = runTest {
        val owner = signIn()
        gateway.onProxyServerApply = { ApiResult.Problem(409, ProxyServerProblemCodes.REVISION_CONFLICT, "trace") }
        val result = repository.publish(owner)
        assertTrue(result is ApiResult.Problem)
        assertEquals(409, (result as ApiResult.Problem).status)
        assertTrue(index.forOwner(owner).none { it.domain == OperationDomain.ProxyServer })
    }

    @Test(expected = IllegalArgumentException::class)
    fun `reading without the capability is refused before any request`() = runTest {
        val owner = signIn(capabilities = setOf(ServerCapabilities.PROXY))
        repository.snapshot(owner)
    }

    @Test fun `export formats carry the reason a format is unavailable`() {
        val options = ProxyServerWire.exportFormats(EXPORT_FORMATS_JSON)
        assertEquals(3, options.size)
        assertTrue(options.first { it.format == ProxyServerExportFormats.SING_BOX }.supported)
        val uri = options.first { it.format == ProxyServerExportFormats.URI }
        assertFalse(uri.supported)
        assertEquals("proxy_server.export_multiple_inbounds", uri.reason)
    }

    @Test fun `saving inbound draft retains revision protocol fields and subscription base`() = runTest {
        val owner = signIn()
        val configuration = ProxyServerWire.snapshot(SNAPSHOT_JSON).configuration
        val request = SaveProxyServerConfiguration(configuration.revision, configuration.inbounds, "https://proxy.example.test")
        gateway.onProxyServerSaveConfiguration = { value, key ->
            val body = org.json.JSONObject(value.body().toByteArray().decodeToString())
            assertEquals(7, body.getLong("expectedRevision")); assertEquals("https://proxy.example.test", body.getString("subscriptionBaseUrl"))
            val inbound = body.getJSONArray("inbounds").getJSONObject(0)
            assertEquals("vlessReality", inbound.getString("protocol")); assertEquals("www.example.com", inbound.getString("handshakeHost"))
            assertFalse(inbound.has("certificateId")); assertTrue(key.isNotBlank())
            ApiResult.Success(OPERATION_ID)
        }
        gateway.onProxyServerOperation = { ApiResult.Success(ProxyWire.operation(OPERATION_JSON.replace("proxy_server.publish", "proxy_server.configuration.save"))) }
        assertTrue(repository.saveConfiguration(owner, request) is ApiResult.Success)
        assertEquals(OPERATION_ID, index.forOwner(owner).single().operationId)
    }
    @Test fun `configuration revision conflict remains a refusal without creating a receipt`() = runTest {
        val owner = signIn()
        gateway.onProxyServerSaveConfiguration = { _, _ -> ApiResult.Problem(409, ProxyServerProblemCodes.REVISION_CONFLICT, null) }
        val result = repository.saveConfiguration(owner, SaveProxyServerConfiguration(1, emptyList(), null))
        assertTrue(result is ApiResult.Problem); assertTrue(index.forOwner(owner).isEmpty())
    }

    private companion object {
        const val OPERATION_ID = "7f0f2b1e-1c2d-4e3f-8a9b-0c1d2e3f4a5b"
        const val OPERATION_JSON = """{"operationId":"$OPERATION_ID","kind":"proxy_server.publish","state":"succeeded",
            "stage":"completed","problemCode":""}"""
        const val INBOUND_ID = "0d1c2b3a-4e5f-4678-9abc-def012345678"
        const val CREDENTIAL_ID = "1a2b3c4d-5e6f-4a8b-9c0d-1e2f3a4b5c6d"
        const val PRINCIPAL_ID = "2b3c4d5e-6f7a-4b8c-9d0e-2f3a4b5c6d7e"
        const val SNAPSHOT_JSON = """
            {"configuration":{"revision":7,"subscriptionBaseUrl":null,"inbounds":[
               {"id":"$INBOUND_ID","name":"edge","protocol":"vlessReality","listenAddress":"0.0.0.0","listenPort":8443,
                "publicHost":"proxy.example.test","publicPort":443,"serverName":"proxy.example.test","certificateId":null,
                "handshakeHost":"www.example.com","handshakePort":443,"webSocketPath":"/proxy","enabled":true}]},
             "principals":[{"id":"$PRINCIPAL_ID","displayName":"Alice","relaxKonOSUserId":null,"credentialCount":1,"removalRevision":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"}],
             "credentials":[{"id":"$CREDENTIAL_ID","principalId":"$PRINCIPAL_ID","name":"phone","inboundIds":["$INBOUND_ID"],
                "enabled":true,"expiresAt":"2027-01-15T00:00:00Z","applied":false,
                "removalRevision":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","subscriptionsToRevoke":0}],
             "subscriptions":[{"id":"3c4d5e6f-7a8b-4c9d-8e1f-3a4b5c6d7e8f","credentialId":"$CREDENTIAL_ID",
                "formats":["uri"],"createdAt":"2026-10-01T10:00:00Z","expiresAt":null,"revoked":true,"removalRevision":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"}],
             "status":{"supported":true,"installed":true,"running":true,"recoveryRequired":false,"version":"1.14.3",
                "configurationHash":"abc","applied":false,"problemCode":"","statisticsSupported":false,"bootEnabled":null},
             "capabilities":{"supported":true,"platform":"linux","architecture":"x64","kernelVersion":"1.14.3",
                "protocols":[{"protocol":"vlessReality","credentialKind":"uuid","udp":false,"requiresCertificate":false,"verified":true}],
                "statistics":false,"logs":false,"serviceControl":true,"bootAutostart":true,"uninstall":true,"subscriptionHosting":true},
             "publishedRevision":2,"previousRevision":null}
        """
        const val EXPORT_FORMATS_JSON = """
            [{"format":"uri","supported":false,"reason":"proxy_server.export_multiple_inbounds"},
             {"format":"sing-box","supported":true,"reason":null},
             {"format":"mihomo","supported":true,"reason":null}]
        """
    }
}
