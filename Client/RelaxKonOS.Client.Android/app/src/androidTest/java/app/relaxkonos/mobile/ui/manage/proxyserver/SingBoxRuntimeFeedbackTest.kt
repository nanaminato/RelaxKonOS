package app.relaxkonos.mobile.ui.manage.proxyserver

import androidx.compose.foundation.layout.Column
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import org.junit.Rule
import org.junit.Test

class SingBoxRuntimeFeedbackTest {
    @get:Rule val rule = createComposeRule()
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext

    @Test fun problemsGroupByRemedyWithoutRenderingUnknownDiagnosticData() {
        val privateDetail = "unknown.private.host.details"
        rule.setContent { MaterialTheme { Column {
            RuntimeProblems(listOf("runtime.source_untrusted", "runtime.release_untrusted",
                "runtime.dependencies_unsatisfied", privateDetail, "runtime.request_failed"))
        } } }
        for (id in listOf(R.string.managed_runtime_trust_changed, R.string.proxy_runtime_dependencies,
            R.string.installation_unknown_problem, R.string.proxy_runtime_request))
            rule.onNodeWithText(context.getString(id)).assertExists()
        rule.onNodeWithText(privateDetail, substring = true).assertDoesNotExist()
    }

    @Test fun unverifiedOperationKeepsIdentityButHidesOldOutcomeAndProgress() {
        val verified = mutableStateOf(true)
        val operation = InstallationOperation("review-operation", InstallationService.SingBox, InstallationKind.Install,
            InstallationState.Failed, InstallationStage.Verifying, 72, InstallationProblemCodes.HEALTH_CHECK_FAILED,
            1, 1, 2, false)
        rule.setContent { MaterialTheme { Column { RuntimeOperationSummary(operation, verified.value) } } }
        val reason = rule.onNodeWithText(context.getString(R.string.installation_problem_health_check_failed))
        val stage = rule.onNodeWithText(context.getString(R.string.installation_stage_verifying), substring = true)
        val progress = rule.onNodeWithText(context.getString(R.string.installation_stage_progress, 72))
        reason.assertExists()
        stage.assertExists()
        progress.assertExists()
        rule.runOnIdle { verified.value = false }
        rule.onNodeWithText(operation.operationId).assertExists()
        rule.onNodeWithText(context.getString(R.string.operations_unverified), substring = true).assertExists()
        reason.assertDoesNotExist()
        stage.assertDoesNotExist()
        progress.assertDoesNotExist()
    }
}
