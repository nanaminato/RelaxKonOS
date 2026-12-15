package app.relaxkonos.mobile.ui.manage.deployments

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.requiredHeight
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.net.DeploymentTemplate
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import org.junit.Rule
import org.junit.Test

class DeploymentCreateDialogTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    @Test fun validationAndNavigationKeepTheStepAndDraftVisible() = verifyWizard(false)

    @Test fun shortWindowScrollsToActionsAndResetsOnNavigation() = verifyWizard(true)

    @Test fun definitionOnlySavesWithoutAnImageOrDeployment() = verifyWizard(false, definitionOnly = true)

    @Test fun imagePreviewMatchesSubmittedArguments() = verifyWizard(false, withArguments = true)

    private fun verifyWizard(short: Boolean, definitionOnly: Boolean = false, withArguments: Boolean = false) {
        var submittedArgs: List<String>? = null
        var savedName: String? = null
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val busy = mutableStateOf(false)
        rule.setContent {
            CompositionLocalProvider(LocalAppContainer provides app.container) {
                MaterialTheme {
                    DeploymentCreateDialog(
                        modifier = if (short) Modifier.requiredHeight(220.dp) else Modifier,
                        templates = listOf(DeploymentTemplate("image", "Image", null, false, true, false, 8080)),
                        submitting = false, submission = null, definitionSubmission = null, snapshot = null,
                        diagnostics = null, stagedArchive = null, archiveStaging = busy.value,
                        imageTags = null, imageTagsRepository = null, imageTagsLoading = false,
                        onLookupImageTags = {}, onDismiss = { error("Unexpected close") },
                        onImageSubmit = { _, source ->
                            check(withArguments && submittedArgs == null)
                            submittedArgs = source.arguments
                        },
                        onDefinitionSubmit = { image, archive ->
                            check(definitionOnly && archive == null && savedName == null)
                            savedName = checkNotNull(image).name
                        },
                        onArchiveStage = {}, onServerArchiveStage = {}, onClearArchive = {},
                        onArchiveSubmit = { _, _ -> error("Unexpected deployment") },
                    )
                }
            }
        }
        fun text(id: Int) = rule.onNodeWithText(rule.activity.getString(id))
        text(R.string.deployments_step_source).assertIsDisplayed()
        rule.onNodeWithText("1 / 7").assertIsDisplayed()
        fun next() {
            val action = text(R.string.deployments_next)
            if (short) action.performScrollTo()
            action.assertIsDisplayed().performClick()
        }
        next()
        rule.onNodeWithText(rule.activity.getString(R.string.deployments_step_error,
            rule.activity.getString(R.string.deployments_name))).assertIsDisplayed()
        text(R.string.deployments_name).performScrollTo().performTextInput("sample-app")
        if (withArguments) {
            text(R.string.deployment_worker).performScrollTo().performClick()
            next()
            text(R.string.deployments_image_reference).performScrollTo().performTextInput("nginx:1.27")
            text(R.string.deployments_arguments).performScrollTo().performTextReplacement(" exact \n\nlast")
            repeat(4) { next() }
            text(R.string.deployments_step_preview).assertIsDisplayed()
            rule.onNodeWithText("“ exact ”", substring = true).performScrollTo().assertIsDisplayed()
            rule.onNodeWithText("“”", substring = true).performScrollTo().assertIsDisplayed()
            text(R.string.deployments_create_and_deploy).performClick()
            rule.runOnIdle { org.junit.Assert.assertEquals(listOf(" exact ", "", "last"), submittedArgs) }
            return
        }
        if (definitionOnly) {
            text(R.string.deployment_worker).performScrollTo().performClick()
            text(R.string.deployments_deploy_now).performScrollTo().performClick()
            rule.onNodeWithText("1 / 6").assertIsDisplayed()
            next()
            text(R.string.deployments_step_runtime).assertIsDisplayed()
            text(R.string.common_back).performClick()
            rule.onNodeWithText("sample-app").assertIsDisplayed()
            repeat(4) { next() }
            text(R.string.deployments_review_definition).assertIsDisplayed()
            rule.onNodeWithText("5 / 6").assertIsDisplayed()
            text(R.string.deployments_replacement_note).assertDoesNotExist()
            text(R.string.deployments_save_definition).performClick()
            text(R.string.deployments_definition_result).assertIsDisplayed()
            rule.runOnIdle { org.junit.Assert.assertEquals("sample-app", savedName) }
            return
        }
        next()
        text(R.string.deployments_step_entry).assertIsDisplayed()
        rule.onNodeWithText("2 / 7").assertIsDisplayed()
        rule.runOnIdle { busy.value = true }
        text(R.string.common_back).assertIsNotEnabled()
        text(R.string.deployments_next).assertIsNotEnabled()
        rule.runOnIdle { busy.value = false }
        if (short) text(R.string.common_back).performScrollTo()
        text(R.string.common_back).assertIsDisplayed().performClick()
        text(R.string.deployments_step_source).assertIsDisplayed()
        rule.onNodeWithText("sample-app").assertIsDisplayed()
    }
}
