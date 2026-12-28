package app.relaxkonos.mobile.ui.manage.deployments

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DeploymentDescriptor
import app.relaxkonos.mobile.core.net.DeploymentVolume
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import java.util.Base64
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assume.assumeTrue
import org.junit.Test

/** The private LinuxSystem fixture keeps the real container and mounts across two empty Core data trees. */
class DeploymentRecoveryLiveTest {
    @Test fun recoverVolumeDescriptorAndReplay() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("deploymentRecoveryPort"))
        val port = requireNotNull(args.getString("deploymentRecoveryPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val tablet = args.getString("useTestLoopback") == "true"
        val packageId = "app.relaxkonos.mobile.statelesscheck"
        require(app.packageName == if (tablet) "$packageId.tablet" else packageId)
        val input = File(app.filesDir, "deployment-recovery")
        val lines = input.readLines()
        check(input.delete() && lines.size == 2)
        val password = lines.first().toCharArray()
        val file = DeploymentDescriptor.read(Base64.getDecoder().decode(lines.last()))
        val session = app.container.session
        val recovery = app.container.backupRecovery
        val deployments = app.container.deployments
        val owner = try {
            runBlocking {
                val host = if (tablet) "127.0.0.1" else "10.0.2.2"
                val address = ServerConnectionIdentityRules.direct("http://$host:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        runBlocking {
            try {
                check(recovery.canTransfer(owner))
                check((deployments.applications(owner) as ApiResult.Success).value.isEmpty())
                val restored = (recovery.restoreDescriptor(owner, file) as ApiResult.Success).value
                check(restored.id == file.applicationId && restored.name == "probe-volume")
                check(restored.volumes.size == 2 && restored.volumes.toSet() == setOf(
                    DeploymentVolume("state", "/state", false), DeploymentVolume("assets", "/assets", true)))
                val replay = recovery.restoreDescriptor(owner, file)
                check(replay is ApiResult.Success && replay.value == restored)

                val corrupt = JSONObject(file.bytes().decodeToString())
                val ciphertext = corrupt.getString("Ciphertext")
                corrupt.put("Ciphertext", (if (ciphertext.startsWith("A")) "B" else "A") + ciphertext.drop(1))
                val changed = DeploymentDescriptor.read(corrupt.toString().encodeToByteArray())
                check(changed.key == file.key)
                val conflict = recovery.restoreDescriptor(owner, changed)
                check(conflict is ApiResult.Problem && conflict.status == 409)

                val current = (deployments.snapshot(owner, restored.id) as ApiResult.Success).value
                check(current.application.id == restored.id && current.application.actualState.equals("running", true))
                check(current.revisions.size == 2 && current.revisions.single { it.isCurrent }.number == 2)
                check(current.operations.isEmpty() && current.activeOperation == null)
                val exported = (recovery.exportDescriptor(owner, restored.id) as ApiResult.Success).value
                check(exported.key != file.key && exported.applicationId == restored.id)
                File(app.filesDir, "deployment-recovery-export").writeBytes(exported.bytes())
                withTimeout(40_000) {
                    val takeover = File(app.filesDir, "deployment-recovery-taken")
                    while (!takeover.exists()) delay(100)
                }
                // The old token is still valid for reads. Authorization must precede idempotent replay.
                val deniedReplay = recovery.restoreDescriptor(owner, file)
                check(deniedReplay is ApiResult.Problem && deniedReplay.status == 403)
                val deniedExport = recovery.exportDescriptor(owner, restored.id)
                check(deniedExport is ApiResult.Problem && deniedExport.status == 403)
                val observer = (deployments.snapshot(owner, restored.id) as ApiResult.Success).value
                check(observer.revisions == current.revisions && observer.operations.isEmpty())
            } finally {
                session.logout()
            }
            check(!recovery.canTransfer(owner))
        }
    }
}
