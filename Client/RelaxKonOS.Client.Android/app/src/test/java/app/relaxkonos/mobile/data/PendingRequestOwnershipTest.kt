package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class PendingRequestOwnershipTest {
    private class Storage : InstallationRequestStorage, BackupRecoveryRequestStorage {
        private var bytes: ByteArray? = null
        override fun read() = bytes?.copyOf()
        override fun write(bytes: ByteArray) { this.bytes = bytes.copyOf() }
    }

    private suspend fun owner(user: String = "review", url: String = "https://control-review.invalid"): SessionState.Active {
        val gateway = FakeGateway()
        gateway.onLogin = { _, _, _ -> ApiResult.Success(loginSession(userName = user)) }
        val session = AuthSession(gateway)
        session.login(ServerConnectionIdentityRules.direct(url), user, "test".toCharArray()) {}
        return session.state.value as SessionState.Active
    }

    @Test fun journalsIsolateReusedNamesAndWorkspacesAfterRestart() = runTest {
        val original = owner()
        val otherAccount = owner("other").copy(userName = original.userName)
        val peer = original.copy(workspaceId = "other")
        val renamed = original.copy(userName = "renamed")
        val backup = Storage()
        val certificate = Storage()
        val firewall = Storage()
        val settings = Storage()
        val installation = Storage()
        val proxy = Storage()
        val scripts = Storage()
        val smb = Storage()
        val tunnels = Storage()
        fun write(actor: SessionState.Active) {
            BackupRecoveryRequestJournal(backup).begin(actor, "application")
            CertificateRequestJournal(certificate).begin(actor, "certificate", CertificateAction.Delete, "digest")
            FirewallMutationJournal(firewall).begin(actor, FirewallChangeKind.Enabled)
            HostSettingsJournal(settings).record(actor, HostSettingKind.Time, HostSettingsPlan(
                java.util.UUID.randomUUID().toString(), HostSettingsTarget("host/time", "host", null),
                "revision", "2030-01-01T00:00:00Z", emptyList(), "hostTimeChange", "host/time", "pending", "time"))
            InstallationRequestJournal(installation).begin(actor, InstallationService.Nginx, InstallationKind.Install, "digest")
            ProxyRequestJournal(proxy).begin(actor, null, null, ProxyWrite.Settings)
            ScriptRequestJournal(scripts).begin(actor, PendingScriptRequest("task", false))
            SmbMutationJournal(smb).begin(actor, SmbChange(SmbChangeKind.Start))
            assertTrue(TunnelMutationJournal(tunnels).begin(PendingTunnelMutation(actor.serviceId, actor.userId,
                actor.workspaceId, TunnelMutation.Apply, "profile", "profile")))
        }
        fun read(actor: SessionState.Active) = listOf(
            BackupRecoveryRequestJournal(backup).pending(actor, "application"),
            CertificateRequestJournal(certificate).pending(actor).singleOrNull(),
            FirewallMutationJournal(firewall).pending(actor).singleOrNull(),
            HostSettingsJournal(settings).references(actor).singleOrNull(),
            InstallationRequestJournal(installation).pending(actor).singleOrNull(),
            ProxyRequestJournal(proxy).pending(actor).singleOrNull(),
            ScriptRequestJournal(scripts).pending(actor),
            SmbMutationJournal(smb).pending(actor).singleOrNull(),
            TunnelMutationJournal(tunnels).pending(actor).singleOrNull(),
        )
        write(original)
        val expected = read(original)
        assertTrue(expected.all { it != null })
        for (other in listOf(peer, otherAccount, original.copy(serviceId = "another-host"))) {
            assertTrue(read(other).all { it == null })
            write(other)
            assertTrue(read(other).all { it != null })
            assertEquals(expected, read(renamed))
        }
    }
}
