package app.relaxkonos.mobile.ui.manage.tunnels

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import java.util.UUID
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Test

class TunnelHandoffTest {
    @Test fun takeControlAndUpdateDesktopProfile() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("tunnelHandoffPort"))
        val port = requireNotNull(args.getString("tunnelHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "tunnel-handoff")
        val (secret, id) = input.readLines()
        check(input.delete())
        val session = app.container.session
        val tunnels = app.container.tunnels
        val password = secret.toCharArray()
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct("http://10.0.2.2:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        runBlocking {
            val status = (tunnels.frps(owner) as ApiResult.Success).value
            check(status.tokenConfigured && status.dashboardPasswordConfigured)
            check(status.token == null && status.dashboardPassword == null)
            val editing = (tunnels.frpsEditing(owner, status.revision) as ApiResult.Success).value
            try {
                check(editing.token?.size == 32 && editing.configuration.dashboardPassword?.length == 48)
            } finally { editing.token?.fill('\u0000') }
            val profile = (tunnels.facts(owner) as ApiResult.Success).value.profiles.single()
            check(profile.id == id && profile.port == 18085 && profile.revision == 1L)
            check(profile.token == null && profile.tokenConfigured)
            val token = (tunnels.tokenForEditing(owner, profile) as ApiResult.Success).value
            check(token.matches(Regex("[0-9a-f]{32}")))
            val request = TunnelProfileRequest(profile.name, profile.host, 18084, profile.auth, profile.tls,
                profile.runtimeMode, profile.externalPath, profile.revision)
            check(tunnels.saveProfile(owner, id, request) is ApiResult.Success)
            val updated = (tunnels.facts(owner) as ApiResult.Success).value.profiles.single()
            check(updated.id == id && updated.port == 18084 && updated.revision == 2L && updated.token == null)
            check(tunnels.tokenForEditing(owner, profile) is ApiResult.Problem)
            val next = UUID.randomUUID().toString()
            check(tunnels.setToken(owner, id, next) is ApiResult.Success)
            check((tunnels.tokenForEditing(owner, updated) as ApiResult.Success).value == next)
            val draft = (tunnels.facts(owner) as ApiResult.Success).value.definitions.single()
            check(draft.profileId == id && draft.name == "android" && draft.revision == 1L)
            check(tunnels.deleteDefinition(owner, draft) is ApiResult.Success)
            check((tunnels.facts(owner) as ApiResult.Success).value.definitions.isEmpty())
            check((tunnels.tokenForEditing(owner, updated) as ApiResult.Success).value == next)
            val temporary = (tunnels.saveProfile(owner, null, request.copy(name = "android-profile",
                port = 18089, expectedRevision = null)) as ApiResult.Success).value
            check(tunnels.setToken(owner, temporary.id, UUID.randomUUID().toString()) is ApiResult.Success)
            val selected = (tunnels.facts(owner) as ApiResult.Success).value.profiles.single { it.id == temporary.id }
            check(selected.tokenConfigured && tunnels.deleteProfile(owner, selected) is ApiResult.Success)
            check((tunnels.facts(owner) as ApiResult.Success).value.profiles.single().id == id)
            check(tunnels.pending(owner).isEmpty())
        }
    }
}
