package app.relaxkonos.mobile.ui.manage.guardian

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.GuardianDefinition
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assume.assumeTrue
import org.junit.Test

/** Requires the empty private LinuxSystem installation in linux_system_guardian_boot.sh. */
class GuardianRecoveryLiveTest {
    @Test fun restoreStoppedDefinitionAndReExport() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("guardianRecoveryPort"))
        val port = requireNotNull(args.getString("guardianRecoveryPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val tablet = args.getString("useTestLoopback") == "true"
        val packageId = "app.relaxkonos.mobile.statelesscheck"
        require(app.packageName == if (tablet) "$packageId.tablet" else packageId)
        val input = File(app.filesDir, "guardian-recovery")
        val password = input.readText().toCharArray()
        check(input.delete() && password.size == 64)
        val session = app.container.session
        val guardian = app.container.guardian
        val owner = try {
            runBlocking {
                val host = if (tablet) "127.0.0.1" else "10.0.2.2"
                val address = ServerConnectionIdentityRules.direct("http://$host:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        val id = UUID.randomUUID().toString().replace("-", "")
        runBlocking {
            try {
                check(owner.controller && (guardian.status(owner) as ApiResult.Success).value.running)
                check((guardian.workloads(owner) as ApiResult.Success).value.isEmpty())
                val requested = GuardianDefinition(id, "Mobile recovery", "/usr/bin/sleep", listOf("90"),
                    "/home/rktest", true, 10, 3, null, "rktest", null)
                val original = (guardian.save(owner, null, requested, null) as ApiResult.Success).value
                check(original.enabledOnBoot && original.runAs == "rktest" && !original.runAsIdentity.isNullOrBlank())
                val saved = (guardian.backup(owner, id) as ApiResult.Success).value
                val envelope = saved.decodeToString()
                check(requested.name !in envelope && requested.executablePath !in envelope)
                val conflict = guardian.restore(owner, saved)
                check(conflict is ApiResult.Problem && conflict.status == 409)
                check((guardian.definition(owner, id) as ApiResult.Success).value == original)
                check(guardian.delete(owner, id) is ApiResult.Success)
                val corrupt = JSONObject(envelope)
                val field = corrupt.keys().asSequence().single { it.equals("ciphertext", ignoreCase = true) }
                val ciphertext = corrupt.getString(field)
                corrupt.put(field, (if (ciphertext.startsWith("A")) "B" else "A") + ciphertext.drop(1))
                val refused = guardian.restore(owner, corrupt.toString().encodeToByteArray())
                check(refused is ApiResult.Problem && refused.status == 409)
                check((guardian.workloads(owner) as ApiResult.Success).value.isEmpty())
                check(guardian.restore(owner, saved) is ApiResult.Success)
                check((guardian.definition(owner, id) as ApiResult.Success).value == original.copy(enabledOnBoot = false))
                val replay = guardian.restore(owner, saved)
                check(replay is ApiResult.Problem && replay.status == 409)
                val row = (guardian.workloads(owner) as ApiResult.Success).value.single()
                check(row.id == id && !row.enabledOnBoot && row.processId == null &&
                    row.actualState.equals("stopped", true) && row.desiredState.equals("stopped", true))
                val exported = (guardian.backup(owner, id) as ApiResult.Success).value
                check(!saved.contentEquals(exported))
                File(app.filesDir, "guardian-recovery-export").writeBytes(exported)
            } finally {
                session.logout()
            }
            try {
                guardian.backup(owner, id)
                error("Stale session was accepted")
            } catch (_: CancellationException) { }
        }
    }
}
