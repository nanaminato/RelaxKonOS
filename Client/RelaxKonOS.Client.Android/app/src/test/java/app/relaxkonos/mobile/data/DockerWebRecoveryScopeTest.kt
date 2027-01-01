package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.FakeGateway
import app.relaxkonos.mobile.loginSession
import app.relaxkonos.mobile.core.auth.*
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import kotlinx.coroutines.test.runTest
import org.junit.Assert.*
import org.junit.Test

class DockerWebRecoveryScopeTest {
    private class Storage : InstallationRequestStorage {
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

    @Test fun sameTargetCannotReuseOrEraseAnotherWorkspaceIntent() = runTest {
        val original = owner()
        val peer = original.copy(workspaceId = "other")
        val web = WebServerRequestJournal(Storage())
        val compose = DockerComposeJournal(Storage())
        val docker = DockerControlJournal(Storage())
        val sites = WebSiteMutationJournal(Storage())
        val change = DockerControlChange(DockerControlKind.MirrorCreate, mirror = DockerMirrorRequest("name", "test.invalid"))
        val site = PendingSiteMutation(original.serviceId, original.userId, original.workspaceId,
            java.util.UUID.randomUUID().toString(), "server", "site", true, "digest", null)
        val webRecord = web.begin(original, "server", "start")
        val composeRecord = compose.begin(original, "project", "start")
        val control = docker.begin(original, change)
        sites.begin(site)
        for (other in listOf(peer, owner("other").copy(userName = original.userName))) {
            assertTrue(web.pending(other).isEmpty())
            assertTrue(compose.pending(other).isEmpty())
            assertTrue(docker.pending(other).isEmpty())
            assertTrue(sites.pending(other).isEmpty())
        }
        web.complete(web.begin(peer, "server", "stop"))
        compose.complete(compose.begin(peer, "project", "stop"))
        docker.complete(docker.begin(peer, change))
        sites.complete(sites.begin(site.copy(workspaceId = peer.workspaceId)))
        val renamed = original.copy(userName = "renamed")
        assertEquals(webRecord, web.pending(renamed).single())
        assertEquals(composeRecord, compose.pending(renamed).single())
        assertEquals(control, docker.pending(renamed).single())
        assertEquals(site.copy(attempted = true), sites.pending(renamed).single())
    }
}
