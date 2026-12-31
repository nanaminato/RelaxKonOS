package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.security.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.*
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class SmbRepositoryTest {
    private class Storage : InstallationRequestStorage {
        var bytes: ByteArray? = null
        var failWrites = false
        override fun read() = bytes
        override fun write(bytes: ByteArray) { check(!failWrites); this.bytes = bytes.copyOf() }
    }
    private val gateway = FakeGateway(); private val session = AuthSession(gateway); private val storage = Storage()
    private val journal = SmbMutationJournal(storage)
    private val elevation = ElevationRepository(gateway, session, CredentialVault(InMemoryVaultStorage(), FakeVaultCrypto()), app.relaxkonos.mobile.data.UsageMemoryStore(app.relaxkonos.mobile.data.InMemoryUsageMemoryStorage()))
    private val repository = SmbRepository(gateway, session, elevation, journal)
    private val facts = SmbFacts(SmbCapabilities(true, true, true, false, true, true, true, true, true, true, true, null),
        SmbStatus(SmbRuntimeState.Running, "4.20", true, true, null),
        listOf(SmbShare("opaque", "share", "/srv/data", null, false, true, false, emptyList(), true, false)),
        listOf(SmbUser("alice", true, true)), SmbConnection("host", 445, "prefix", "smb://host/"), "complete")
    private val receipt = SmbReceipt("11111111-1111-1111-1111-111111111111", true, null, false)
    private val owned = facts.shares!!.single().copy(shareRef = "sh_" + "A".repeat(118),
        revision = "A".repeat(64), ownership = "recorded", permissionsReadable = true, canEdit = true,
        providerId = "windows.netshare", permissions = listOf(SmbPermission("S-1-5-32-544", SmbAccess.Read)))
    private val edit = SmbPermissionIntent(owned, "B".repeat(64),
        listOf(SmbGrantChange("S-1-5-32-544", SmbAccess.Read, SmbAccess.ReadWrite)))
    private val windows = facts.copy(capabilities = facts.capabilities.copy(windowsShareSecuritySupported = true),
        shares = listOf(owned))
    private val change = SmbChange(SmbChangeKind.Password, "alice")
    private suspend fun signIn(manage: Boolean = true, account: String = "alice"): SessionState.Active {
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession().let { it.copy(userName = account,
            server = it.server.copy(capabilities = setOf(ServerCapabilities.FILE_SERVICES), privilegedOperations = manage)) }) }
        session.login(ServerConnectionIdentityRules.direct("https://example.test"), account, "pw".toCharArray()) {}
        gateway.onSmbStatus = { ApiResult.Success(facts.status) }; gateway.onSmbCapabilities = { ApiResult.Success(facts.capabilities) }
        gateway.onSmbShares = { ApiResult.Success(SmbShareObservation("complete", facts.shares!!)) }; gateway.onSmbUsers = { ApiResult.Success(facts.users!!) }
        gateway.onSmbConnection = { ApiResult.Success(facts.connection) }
        return session.state.value as SessionState.Active
    }
    @Test fun `creation reuses original references after elevation and recovers without resubmission`() = runTest {
        val owner = signIn()
        val provider = ElevationAnswerProvider { _, _, _ -> ElevationAnswer("root", "secret".toCharArray()) }
        val draft = SmbShareRequest("team", "D:/private", null, true, true, false, owned.permissions)
        val context = SmbCreationContext("sc_" + "a".repeat(118), "B".repeat(64), "sd_" + "x".repeat(90), Long.MAX_VALUE)
        val review = SmbCreationReview(SmbCreationIntent(context, draft), "sr_" + "c".repeat(43), false)
        var contexts = 0
        var sends = 0
        gateway.onCreationContext = { name, path ->
            contexts++
            assertEquals(draft.name, name)
            assertEquals(draft.path, path)
            ApiResult.Success(context)
        }
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(true, null)) }
        gateway.onPreviewCreation = { assertEquals(review.intent, it); ApiResult.Success(review) }
        assertEquals(review, (repository.previewCreation(owner, windows, draft) as ApiResult.Success).value)
        gateway.onPreviewCreation = { ApiResult.Success(review.copy(id = "changed")) }
        assertTrue(repository.applyPatch(owner, windows, review, provider) { true } is ApiResult.Problem)
        assertTrue(journal.pending(owner).isEmpty())
        gateway.onPreviewCreation = { assertEquals(review.intent, it); ApiResult.Success(review) }
        gateway.onApplyCreation = { id, submitted ->
            sends++
            assertEquals(review, submitted)
            assertEquals(journal.pending(owner).single().markerId, id)
            ApiResult.Transport(null)
        }
        assertTrue(repository.applyPatch(owner, windows, review, provider) { true } is ApiResult.Transport)
        val pending = journal.pending(owner).single()
        assertEquals(SmbChangeKind.CreateShare, pending.kind)
        assertFalse(storage.bytes!!.decodeToString().contains("private"))
        assertTrue(runCatching { repository.applyPatch(owner, windows, review, provider) { true } }.isFailure)
        gateway.onPatchOperation = { id -> ApiResult.Success(SmbPatchReceipt(id, "configurationOnly", true,
            "recorded", "recorded", "configurationOnly", "none")) }
        assertTrue(repository.queryPatch(owner, pending) is ApiResult.Success)
        assertTrue(journal.pending(owner).isEmpty())
        assertEquals(1, contexts)
        assertEquals(1, sends)
    }

    @Test fun `permission confirmation binds both revisions and lost writes use the original marker`() = runTest {
        val owner = signIn()
        val review = SmbPermissionReview(edit, "sp_" + "x".repeat(43), Long.MAX_VALUE, false)
        val provider = ElevationAnswerProvider { _, _, _ -> ElevationAnswer("root", "secret".toCharArray()) }
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(true, null)) }
        gateway.onPreviewPermissions = { ApiResult.Success(review.copy(intent = edit.copy(permissionRevision = "C".repeat(64)))) }
        assertTrue(repository.applyPatch(owner, windows, review, provider) { true } is ApiResult.Problem)
        assertTrue(journal.pending(owner).isEmpty())
        gateway.onPreviewPermissions = { assertEquals(edit, it); ApiResult.Success(review) }
        var sends = 0
        gateway.onApplyPermissions = { id, actual ->
            sends++
            assertEquals(review, actual)
            assertEquals(id, journal.pending(owner).single().markerId)
            ApiResult.Transport(null)
        }
        assertTrue(repository.applyPatch(owner, windows, review, provider) { true } is ApiResult.Transport)
        val marker = journal.pending(owner).single()
        assertEquals(SmbChangeKind.Permissions, marker.kind)
        assertFalse(storage.bytes!!.decodeToString().contains("S-1-5"))
        assertTrue(runCatching { repository.applyPatch(owner, windows, review, provider) { true } }.isFailure)
        gateway.onPatchOperation = { id -> ApiResult.Success(SmbPatchReceipt(id, "verified", true, "notRequired", "recorded", "verified", "none")) }
        assertTrue(repository.queryPatch(owner, marker) is ApiResult.Transport)
        gateway.onPatchOperation = { id -> ApiResult.Success(SmbPatchReceipt(id, "configurationOnly", true, "recorded", "recorded", "configurationOnly", "none")) }
        assertTrue(repository.queryPatch(owner, marker) is ApiResult.Success)
        assertTrue(journal.pending(owner).isEmpty())
        assertEquals(1, sends)
    }
    @Test fun `native shares remain observable with managed share operations disabled`() = runTest {
        val owner = signIn()
        gateway.onSmbCapabilities = { ApiResult.Success(facts.capabilities.copy(windowsShareSecuritySupported = true, sharePermissionChangeSupported = false)) }
        val rows = listOf(owned)
        gateway.onSmbShares = { ApiResult.Success(SmbShareObservation("complete", rows)) }
        val snapshot = (repository.facts(owner) as ApiResult.Success).value
        assertEquals(rows, snapshot.shares)
        assertTrue(snapshot.completeShares)
        assertTrue(runCatching {
            repository.previewPermissions(owner, snapshot, edit)
        }.isFailure)
        assertTrue(journal.pending(owner).isEmpty())
    }

    @Test fun `account outage preserves shares but cannot confirm pending mutation or authorize changes`() = runTest {
        val owner = signIn()
        gateway.onSmbUsers = { ApiResult.Transport(null) }
        val partial = (repository.facts(owner) as ApiResult.Success).value
        assertEquals(facts.shares, partial.shares)
        assertTrue(partial.usersUnavailable)
        assertTrue(runCatching {
            repository.change(owner, partial, SmbChange(SmbChangeKind.Restart), null, ElevationAnswerProvider.Declines)
        }.isFailure)
        val pending = journal.begin(owner, change)
        gateway.onSmbUsers = { ApiResult.Problem(503, "unavailable", null) }
        repository.acceptFacts(owner, pending)
        assertEquals(pending, journal.pending(owner).single())
        gateway.onSmbUsers = { ApiResult.Problem(403, "denied", null) }
        assertTrue(repository.facts(owner) is ApiResult.Problem)
        gateway.onSmbUsers = { ApiResult.Success(facts.users!!) }
        repository.acceptFacts(owner, pending)
        assertTrue(journal.pending(owner).isEmpty())
    }
    @Test fun `lost write persists no body or secret and requires explicit adoption without replay`() = runTest {
        val owner = signIn(); var calls = 0; val secret = "private-secret".toCharArray()
        gateway.onSmbChange = { _, password -> calls++; assertEquals("private-secret", String(password!!)); ApiResult.Transport(null) }
        assertTrue(repository.change(owner, facts, change, secret, ElevationAnswerProvider.Declines).result is ApiResult.Transport)
        assertTrue(secret.all { it == '\u0000' }); assertFalse(storage.bytes!!.decodeToString().contains("private-secret"))
        repository.facts(owner); val pending = SmbMutationJournal(storage).pending(owner).single()
        assertTrue(runCatching { repository.change(owner, facts, change, "private-secret".toCharArray(), ElevationAnswerProvider.Declines) }.isFailure)
        assertEquals(1, calls); assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Success); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `cancelled adoption cannot clear marker after non cooperative read returns`() = runTest {
        val owner = signIn()
        val pending = journal.begin(owner, change)
        lateinit var reply: kotlin.coroutines.Continuation<ApiResult<List<SmbUser>>>
        val delayedGateway = object : RelaxKonGateway by gateway {
            override suspend fun smbUsers(serverUrl: String, accessToken: String): ApiResult<List<SmbUser>> =
                kotlin.coroutines.suspendCoroutine { reply = it }
        }
        val delayedRepository = SmbRepository(delayedGateway, session, elevation, journal)
        val adoption = launch { delayedRepository.acceptFacts(owner, pending) }
        yield(); adoption.cancel()
        reply.resumeWith(Result.success(ApiResult.Success(facts.users!!)))
        adoption.join()
        assertEquals(listOf(pending), repository.pending(owner))
    }
    @Test fun `changed share facts refuse write before journaling or exposing password`() = runTest {
        val owner = signIn(); gateway.onSmbShares = { ApiResult.Success(SmbShareObservation("complete", facts.shares!!.map { it.copy(drifted = true) })) }
        val password = "private-secret".toCharArray()
        assertEquals("file-services.smb.facts_changed", (repository.change(owner, facts, change, password, ElevationAnswerProvider.Declines).result as ApiResult.Problem).code)
        assertTrue(password.all { it == '\u0000' }); assertTrue(repository.pending(owner).isEmpty())
    }
    private fun patchReview(): SmbPatchReview {
        val target = facts.shares!!.single().copy(managed = false, providerId = "samba.disk",
            shareRef = "sh_" + "d".repeat(118), revision = "v1", ownership = "noRecord")
        return SmbPatchReview(SmbPatch(target, "private-note", null), "sr_" + "r".repeat(43),
            System.currentTimeMillis() + 60000, true, emptyList())
    }

    @Test fun `removal requires a single authorized definition and records no directory or grant`() = runTest {
        val owner = signIn()
        val target = patchReview().target.copy(diskFlags = SmbDiskFlags(true, true, false), removalOffered = true)
        val review = patchReview().copy(patch = SmbPatch(target, null, null, removeDefinition = true))
        val snapshot = facts.copy(shares = listOf(target), shareOutcome = "partial", diskPropertiesCovered = true)
        assertTrue(snapshot.covers(review))
        assertFalse(snapshot.copy(capabilities = facts.capabilities.copy(shareRemovalSupported = false)).covers(review))
        assertFalse(snapshot.copy(status = facts.status.copy(state = SmbRuntimeState.Stopped)).covers(review))
        val sibling = target.copy(id = "other", name = "Archive", path = "/srv/other",
            shareRef = "sh_" + "e".repeat(118), removalOffered = false)
        val multi = snapshot.copy(shares = listOf(sibling, target))
        assertTrue(multi.covers(review))
        assertFalse(multi.canReviewRemoval(sibling))
        assertFalse(snapshot.copy(shares = listOf(target, sibling.copy(removalOffered = true))).covers(review))
        assertFalse(snapshot.copy(shares = listOf(target, sibling.copy(revision = "v2"))).covers(review))
        assertFalse(snapshot.copy(shares = listOf(target, owned)).covers(review))
        assertFalse(snapshot.copy(diskPropertiesCovered = false).covers(review))
        assertFalse(snapshot.covers(review.copy(reload = false)))
        val provider = ElevationAnswerProvider { _, _, _ -> ElevationAnswer("admin", "test".toCharArray()) }
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(true, null)) }
        gateway.onPreviewPatch = { ApiResult.Success(review.copy(blockers = listOf("removal_authorization_required"))) }
        val stale = repository.applyPatch(owner, snapshot, review, provider) { true }
        assertEquals(409, (stale as ApiResult.Problem).status)
        assertTrue(journal.pending(owner).isEmpty())
        gateway.onPreviewPatch = { ApiResult.Success(review) }
        var submissions = 0
        gateway.onApplyPatch = { id, submitted ->
            submissions++
            assertEquals(review, submitted)
            assertEquals(id, journal.pending(owner).single().markerId)
            ApiResult.Transport(null)
        }
        assertTrue(repository.applyPatch(owner, snapshot, review, provider) { true } is ApiResult.Transport)
        val pending = journal.pending(owner).single()
        assertEquals(SmbChangeKind.RemoveDefinition, pending.kind)
        assertNull(pending.target)
        gateway.onPatchOperation = { id ->
            ApiResult.Success(SmbPatchReceipt(id, "verified", true, "notRequired", "recorded", "verified", "none"))
        }
        assertTrue(repository.queryPatch(owner, pending) is ApiResult.Success)
        assertTrue(journal.pending(owner).isEmpty())
        assertEquals(1, submissions)
    }

    @Test fun `only isolated Samba properties may use partial coverage`() {
        val review = patchReview()
        val snapshot = facts.copy(shares = listOf(review.target), shareOutcome = "partial", diskPropertiesCovered = true)
        assertTrue(snapshot.covers(review))
        assertFalse(snapshot.copy(diskPropertiesCovered = false).covers(review))
        val target = review.target.copy(diskFlags = SmbDiskFlags(true, true, false))
        val access = review.copy(patch = SmbPatch(target, null, false))
        val eligible = snapshot.copy(shares = listOf(target))
        assertTrue(eligible.covers(access))
        assertFalse(snapshot.covers(access))
        assertFalse(eligible.copy(diskPropertiesCovered = false).covers(access))
        assertFalse(eligible.covers(access.copy(reload = false)))
        assertTrue(runCatching { SmbPatch(target, "mixed", false) }.isFailure)
        for (flags in listOf(SmbDiskFlags(true, true, true), SmbDiskFlags(true, true, null), SmbDiskFlags(true, false, false))) {
            val unsafe = target.copy(diskFlags = flags)
            assertFalse(snapshot.copy(shares = listOf(unsafe)).covers(review.copy(patch = SmbPatch(unsafe, null, false))))
        }
        val other = review.target.copy(providerId = "windows.netshare")
        assertFalse(snapshot.copy(shares = listOf(other)).covers(review.copy(patch = SmbPatch(other, "changed", null))))
    }

    @Test fun `Samba access review must still match after elevation before recording or sending`() = runTest {
        val owner = signIn()
        val original = patchReview()
        val target = original.target.copy(diskFlags = SmbDiskFlags(true, true, false))
        val review = original.copy(patch = SmbPatch(target, null, false))
        val snapshot = facts.copy(shares = listOf(target), shareOutcome = "partial", diskPropertiesCovered = true)
        val provider = ElevationAnswerProvider { _, _, _ -> ElevationAnswer("root", "secret".toCharArray()) }
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(true, null)) }
        var sends = 0
        gateway.onApplyPatch = { id, submitted ->
            sends++
            assertEquals(review, submitted)
            assertEquals(id, journal.pending(owner).single().markerId)
            ApiResult.Success(SmbPatchReceipt(id, "verified", true, "notRequired", "recorded", "verified", "none"))
        }
        gateway.onPreviewPatch = { ApiResult.Success(review.copy(id = "sr_" + "z".repeat(43))) }
        val stale = repository.applyPatch(owner, snapshot, review, provider) { true }
        assertEquals(409, (stale as ApiResult.Problem).status)
        assertTrue(journal.pending(owner).isEmpty())
        assertEquals(0, sends)
        gateway.onPreviewPatch = { assertEquals(review.patch, it); ApiResult.Success(review) }
        assertTrue(repository.applyPatch(owner, snapshot, review, provider) { true } is ApiResult.Success)
        assertTrue(journal.pending(owner).isEmpty())
        assertEquals(1, sends)
    }

    @Test fun `reviewed patch survives lost receipt and repository restart without replay or adoption`() = runTest {
        val owner = signIn()
        val review = patchReview()
        val snapshot = facts.copy(shares = listOf(review.patch.target))
        var sends = 0
        var operation = ""
        gateway.onElevation = { _, _, capability, target, _, _ ->
            assertEquals("smbManage", capability)
            assertEquals("smb:managed", target)
            ApiResult.Success(ElevationGrant(true, null))
        }
        gateway.onPreviewPatch = { assertEquals(review.patch, it); ApiResult.Success(review) }
        gateway.onApplyPatch = { id, submitted ->
            sends++
            operation = id
            assertEquals(review, submitted)
            assertEquals(id, journal.pending(owner).single().markerId)
            ApiResult.Transport(null)
        }
        val provider = ElevationAnswerProvider { _, _, _ -> ElevationAnswer("root", "secret".toCharArray()) }
        assertTrue(repository.applyPatch(owner, snapshot, review, provider) { true } is ApiResult.Transport)
        val stored = storage.bytes!!.decodeToString()
        for (secret in listOf(review.patch.target.path, review.id, review.patch.target.shareRef, "private-note", "secret"))
            assertFalse(stored.contains(secret))
        val recovered = SmbRepository(gateway, session, elevation, SmbMutationJournal(storage))
        val pending = recovered.pending(owner).single()
        assertEquals(operation, pending.markerId)
        assertNull(pending.target)
        assertTrue(runCatching { recovered.acceptFacts(owner, pending) }.isFailure)
        assertTrue(runCatching { recovered.applyPatch(owner, snapshot, review, provider) { true } }.isFailure)
        val verified = SmbPatchReceipt(operation, "verified", true, "notRequired", "recorded", "verified", "none")
        for (wrong in listOf(verified.copy(id = "other"), verified.copy(audit = "failed"),
            verified.copy(stage = "reconciliationRequired", recovery = "expectedAfter"))) {
            gateway.onPatchOperation = { assertEquals(operation, it); ApiResult.Success(wrong) }
            recovered.queryPatch(owner, pending)
            assertEquals(pending, recovered.pending(owner).single())
        }
        gateway.onPatchOperation = { assertEquals(operation, it); ApiResult.Success(verified) }
        assertEquals(ApiResult.Success(verified), recovered.queryPatch(owner, pending))
        assertTrue(recovered.pending(owner).isEmpty())
        assertEquals(1, sends)
    }

    @Test fun `only explicit audit preflight rejection releases a pending patch`() = runTest {
        val owner = signIn()
        val review = patchReview()
        val snapshot = facts.copy(shares = listOf(review.patch.target))
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(true, null)) }
        gateway.onPreviewPatch = { ApiResult.Success(review) }
        val provider = ElevationAnswerProvider { _, _, _ -> ElevationAnswer("root", "secret".toCharArray()) }
        for (reason in listOf("audit_unavailable", "audit_incomplete")) {
            gateway.onApplyPatch = { _, _ -> ApiResult.Problem(503, "file-services.smb.$reason", null) }
            assertTrue(repository.applyPatch(owner, snapshot, review, provider) { true } is ApiResult.Problem)
            assertEquals(reason == "audit_unavailable", journal.pending(owner).isEmpty())
        }
    }

    @Test fun `recorded windows remarks require ledger confirmation even after reopening the journal`() = runTest {
        val owner = signIn()
        val original = patchReview()
        val target = original.patch.target.copy(managed = true, ownership = "recorded", providerId = "windows.netshare")
        val review = original.copy(patch = SmbPatch(target, "reviewed", null), reload = false)
        assertFalse(target.copy(ownership = "unknown").patchEligible)
        assertFalse(target.copy(drifted = true).patchEligible)
        assertFalse(target.copy(providerId = "samba.disk").patchEligible)
        val snapshot = facts.copy(shares = listOf(target))
        gateway.onElevation = { _, _, _, _, _, _ -> ApiResult.Success(ElevationGrant(true, null)) }
        gateway.onPreviewPatch = { ApiResult.Success(review) }
        fun reply(id: String, ledger: String) = ApiResult.Success(
            SmbPatchReceipt(id, "verified", true, ledger, "recorded", "verified", "none"))
        gateway.onApplyPatch = { id, _ -> reply(id, "notRequired") }
        val provider = ElevationAnswerProvider { _, _, _ -> ElevationAnswer("root", "secret".toCharArray()) }
        assertTrue(repository.applyPatch(owner, snapshot, review, provider) { true } is ApiResult.Transport)
        val reopened = SmbRepository(gateway, session, elevation, SmbMutationJournal(storage))
        val marker = reopened.pending(owner).single()
        assertEquals(SmbChangeKind.PatchOwnedShare, marker.kind)
        gateway.onPatchOperation = { reply(it, "notRequired") }
        assertTrue(reopened.queryPatch(owner, marker) is ApiResult.Transport)
        assertEquals(marker, reopened.pending(owner).single())
        gateway.onPatchOperation = { reply(it, "recorded") }
        assertTrue(reopened.queryPatch(owner, marker) is ApiResult.Success)
        assertTrue(reopened.pending(owner).isEmpty())
    }

    @Test fun `patch denied expired drifted or abandoned during elevation never dispatches`() = runTest {
        val owner = signIn()
        val review = patchReview()
        val snapshot = facts.copy(shares = listOf(review.patch.target))
        var calls = 0
        val provider = ElevationAnswerProvider { _, _, _ -> ElevationAnswer("root", "secret".toCharArray()) }
        var selected = true
        gateway.onElevation = { _, _, _, _, _, _ -> calls++; ApiResult.Success(ElevationGrant(true, null)) }
        for (blocked in listOf(review.copy(expiresAt = 0), review.copy(blockers = listOf("coverage_incomplete")),
            review.copy(reload = null))) {
            assertTrue(repository.applyPatch(owner, snapshot, blocked, provider) { true } is ApiResult.Problem)
        }
        assertEquals(0, calls)
        gateway.onPreviewPatch = { ApiResult.Success(review.copy(id = "changed")) }
        assertTrue(repository.applyPatch(owner, snapshot, review, provider) { true } is ApiResult.Problem)
        gateway.onElevation = { _, _, _, _, _, _ -> selected = false; ApiResult.Success(ElevationGrant(true, null)) }
        gateway.onPreviewPatch = { error("Abandoned review") }
        assertTrue(repository.applyPatch(owner, snapshot, review, provider) { selected } is ApiResult.Problem)
        assertTrue(journal.pending(owner).isEmpty())
    }

    @Test fun `SMB elevation uses exact capability target and rereads after authorization`() = runTest {
        val owner = signIn(); var calls = 0; val admin = "admin-secret".toCharArray()
        gateway.onSmbChange = { _, _ -> calls++; ApiResult.Problem(403, "file-services.smb.elevation_required", null) }
        gateway.onElevation = { _, _, capability, target, _, _ ->
            assertEquals("smbManage", capability); assertEquals("smb:managed", target)
            gateway.onSmbUsers = { ApiResult.Success(listOf(SmbUser("alice", false, true))) }; ApiResult.Success(ElevationGrant(true, null))
        }
        val result = repository.change(owner, facts, change, "private-secret".toCharArray(), ElevationAnswerProvider { _, _, _ -> ElevationAnswer("root", admin) }).result
        assertEquals("file-services.smb.facts_changed", (result as ApiResult.Problem).code); assertEquals(1, calls)
        assertTrue(admin.all { it == '\u0000' }); assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `share coverage and action decisions guard edits independently from reference rotation`() = runTest {
        val owner = signIn()
        val target = owned.copy(canEdit = false)
        val base = windows.copy(shares = listOf(target))
        assertTrue(base.sameEvidence(base.copy(shares = listOf(target.copy(shareRef = "second")))))
        assertFalse(base.sameEvidence(base.copy(shares = listOf(target.copy(revision = "v2")))))
        for (blocked in listOf(base, base.copy(shareOutcome = "partial", shares = listOf(target.copy(canEdit = true))))) {
            assertTrue(runCatching {
                repository.previewPermissions(owner, blocked, edit.copy(target = blocked.shares!!.single()))
            }.isFailure)
        }
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `receipt stays unknown if post write facts fail and can later be adopted`() = runTest {
        val owner = signIn()
        gateway.onSmbChange = { _, _ -> gateway.onSmbShares = { ApiResult.Transport(null) }; ApiResult.Success(receipt) }
        assertTrue(repository.change(owner, facts, SmbChange(SmbChangeKind.Stop), null, ElevationAnswerProvider.Declines).result is ApiResult.Success)
        val pending = repository.pending(owner).single(); assertEquals(receipt.operationId, pending.receiptId)
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Transport); assertEquals(1, repository.pending(owner).size)
        gateway.onSmbShares = { ApiResult.Success(SmbShareObservation("complete", emptyList())) }
        assertTrue(repository.acceptFacts(owner, pending) is ApiResult.Success); assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `only managed undrifted shares and eligible Samba accounts can change`() = runTest {
        val owner = signIn()
        listOf(windows.copy(shares = listOf(owned.copy(managed = false))), windows.copy(shares = listOf(owned.copy(drifted = true)))).forEach {
            assertTrue(runCatching { repository.previewPermissions(owner, it, edit.copy(target = it.shares!!.single())) }.isFailure)
        }
        assertTrue(runCatching { repository.change(owner, facts.copy(users = listOf(SmbUser("alice", true, false))), change, "private-secret".toCharArray(), ElevationAnswerProvider.Declines) }.isFailure)
        assertTrue(runCatching { repository.change(owner, facts.copy(capabilities = facts.capabilities.copy(sambaCredentialsSupported = false)), change, "private-secret".toCharArray(), ElevationAnswerProvider.Declines) }.isFailure)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `unsupported state does not query unavailable collections but install support remains visible`() = runTest {
        val owner = signIn(); gateway.onSmbStatus = { ApiResult.Success(facts.status.copy(state = SmbRuntimeState.NotInstalled)) }
        gateway.onSmbShares = { error("No collection query before installation") }; gateway.onSmbUsers = { error("No user query before installation") }
        val result = (repository.facts(owner) as ApiResult.Success).value
        assertNull(result.shares); assertNull(result.users); assertTrue(result.capabilities.installSupported)
        val observer = signIn(false); assertTrue(runCatching { repository.change(observer, facts, SmbChange(SmbChangeKind.Stop), null, ElevationAnswerProvider.Declines) }.isFailure)
    }
    @Test fun `switched sessions and corrupt storage refuse original writes`() = runTest {
        val owner = signIn(); storage.bytes = byteArrayOf(1, 2)
        assertTrue(runCatching { repository.change(owner, facts, SmbChange(SmbChangeKind.Stop), null, ElevationAnswerProvider.Declines) }.isFailure)
        storage.bytes = null; signIn(account = "bob")
        assertTrue(runCatching { repository.facts(owner) }.exceptionOrNull() is CancellationException)
    }
    @Test fun `cancelling while awaiting mutation lock still zeroes password`() = runTest {
        val owner = signIn(); val prompt = CompletableDeferred<Unit>(); val answer = CompletableDeferred<ElevationAnswer?>()
        gateway.onSmbChange = { _, _ -> ApiResult.Problem(403, "file-services.smb.elevation_required", null) }
        val first = launch { repository.change(owner, facts, SmbChange(SmbChangeKind.Stop), null, ElevationAnswerProvider { _, _, _ -> prompt.complete(Unit); answer.await() }) }
        prompt.await(); val password = "waiting-secret".toCharArray()
        val waiting = launch { repository.change(owner, facts, change, password, ElevationAnswerProvider.Declines) }
        yield(); waiting.cancelAndJoin(); assertTrue(password.all { it == '\u0000' }); first.cancelAndJoin()
        assertEquals(1, repository.pending(owner).size)
    }
    @Test fun `successful synchronous receipt and reread clear marker without inventing remote task`() = runTest {
        val owner = signIn(); gateway.onSmbChange = { _, _ -> ApiResult.Success(receipt) }
        assertEquals(receipt, (repository.change(owner, facts, SmbChange(SmbChangeKind.Stop), null, ElevationAnswerProvider.Declines).result as ApiResult.Success).value)
        assertTrue(repository.pending(owner).isEmpty())
    }
    @Test fun `known receipt survives verification exception without replay and clears password`() = runTest {
        val owner = signIn(); val secret = "private-secret".toCharArray(); var writes = 0
        gateway.onSmbChange = { _, _ -> writes++; gateway.onSmbCapabilities = { error("private verification failure") }; ApiResult.Success(receipt) }
        val outcome = repository.change(owner, facts, change, secret, ElevationAnswerProvider.Declines)
        assertEquals(ApiResult.Success(receipt), outcome.result)
        assertEquals(ApiResult.Transport(null), outcome.facts)
        assertEquals(receipt.operationId, repository.pending(owner).single().receiptId)
        assertEquals(1, writes); assertTrue(secret.all { it == '\u0000' })
    }
    @Test fun `cancelled readback in active coroutine retains authoritative receipt`() = runTest {
        val owner = signIn()
        gateway.onSmbChange = { _, _ -> gateway.onSmbCapabilities = { throw CancellationException("verification cancelled") }; ApiResult.Success(receipt) }
        val outcome = repository.change(owner, facts, SmbChange(SmbChangeKind.Stop), null, ElevationAnswerProvider.Declines)
        assertEquals(ApiResult.Success(receipt), outcome.result)
        assertEquals(ApiResult.Transport(null), outcome.facts)
        assertEquals(receipt.operationId, repository.pending(owner).single().receiptId)
    }
    @Test fun `local receipt persistence failure retains host result and original marker`() = runTest {
        val owner = signIn(); val secret = "private-secret".toCharArray()
        gateway.onSmbChange = { _, _ -> storage.failWrites = true; ApiResult.Success(receipt) }
        val outcome = repository.change(owner, facts, change, secret, ElevationAnswerProvider.Declines)
        assertEquals(ApiResult.Success(receipt), outcome.result)
        assertEquals(ApiResult.Success(facts), outcome.facts)
        assertTrue(outcome.storageFailed); assertNotNull(repository.pending(owner).single())
        assertTrue(secret.all { it == '\u0000' })
    }

}
