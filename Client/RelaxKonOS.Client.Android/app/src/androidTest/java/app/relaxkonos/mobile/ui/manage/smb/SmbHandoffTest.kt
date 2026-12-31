package app.relaxkonos.mobile.ui.manage.smb

import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.ElevationAnswer
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Test

class SmbHandoffTest {
    @Test fun takeControlAndRestoreReadOnly() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("smbHandoffPort"))
        val removing = args.getString("smbRemoveDefinition") == "true"
        val port = requireNotNull(args.getString("smbHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        require(app.packageName == "app.relaxkonos.mobile.statelesscheck")
        val input = File(app.filesDir, "smb-handoff")
        val (secret, id) = input.readLines()
        check(input.delete())
        val session = app.container.session
        val smb = app.container.smb
        val password = secret.toCharArray()
        val owner = try {
            runBlocking {
                val address = ServerConnectionIdentityRules.direct("http://10.0.2.2:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
                session.state.value as SessionState.Active
            }
        } finally { password.fill('\u0000') }
        runBlocking {
            val gateway = app.container.gateway
            val token = requireNotNull(session.accessToken)
            val desktop = gateway.smbPatchOperation(owner.effectiveBaseUrl, token, id)
            check(desktop is ApiResult.Problem && desktop.status == 404) {
                "Expected a device-scoped receipt, got ${(desktop as? ApiResult.Problem)?.status}"
            }
            val facts = (smb.facts(owner) as ApiResult.Success).value
            check(facts.shareOutcome == "partial" && facts.diskPropertiesCovered && !facts.usersUnavailable)
            val initial = requireNotNull(facts.shares)
            val target = initial.single { it.name == "Documents" }
            val retained = initial.filter { it != target }
            if (removing) {
                check(retained.map { it.name }.sorted() == listOf("Archive", "PublicDocs"))
                check(retained.none { facts.canReviewRemoval(it) })
            } else check(retained.isEmpty())
            check(target.name == "Documents" && target.providerId == "samba.disk" && !target.managed)
            check(target.diskFlags?.readOnly == removing && target.description == "Original remark")
            val change = if (removing) {
                check(target.path == "/srv/fixture" && facts.canReviewRemoval(target))
                SmbPatch(target, null, null, removeDefinition = true)
            } else {
                check(target.removalBlock == SmbRemovalBlock.Evidence)
                SmbPatch(target, null, true)
            }
            val review = (smb.previewPatch(owner, facts, change) as ApiResult.Success).value
            check(review.applicable() && review.reload == true && facts.covers(review))
            val result = smb.applyPatch(owner, facts, review, { _, capability, scope ->
                check(capability == "smbManage" && scope == "smb:managed")
                ElevationAnswer("rktest", secret.toCharArray())
            }) { true }
            check(result is ApiResult.Success) { "Apply status ${(result as? ApiResult.Problem)?.status}" }
            val receipt = result.value
            check(receipt.id != id && receipt.resolved && receipt.stage == "verified" && receipt.ledger == "notRequired")
            check(smb.pending(owner).isEmpty())
            check(gateway.smbPatchOperation(owner.effectiveBaseUrl, token, receipt.id) == result)
            val current = (smb.facts(owner) as ApiResult.Success).value
            if (removing) {
                val remaining = requireNotNull(current.shares)
                check(current.diskPropertiesCovered && remaining.size == retained.size)
                for (item in retained) {
                    val after = remaining.single { it.id == item.id }
                    check(after.revision != item.revision && !after.removalOffered)
                    check(after.copy(revision = item.revision, shareRef = item.shareRef) == item)
                }
            } else {
                val restored = requireNotNull(current.shares).single()
                check(restored.diskFlags?.readOnly == true && restored.revision != target.revision)
                check(restored.name == target.name && restored.path == target.path && restored.description == target.description)
            }
            File(app.filesDir, "smb-handoff-result").writeText(receipt.id)
        }
    }
}
