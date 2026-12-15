package app.relaxkonos.mobile.ui.connect

import android.graphics.Bitmap
import androidx.activity.compose.setContent
import androidx.lifecycle.ViewModelProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.MainActivity
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.security.model.SavedLogin
import java.io.File
import org.junit.Rule
import org.junit.Test

/** Exercise the production login entry without sending credentials or touching a remote server. */
class RecentLoginPageTest {
    @get:Rule val rule = createEmptyComposeRule()

    @Test fun invalidTunnelPortReopensDetailsForBothActions() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        ActivityScenario.launch(MainActivity::class.java).use { scenario ->
            lateinit var login: LoginViewModel
            scenario.onActivity { activity ->
                login = ViewModelProvider(activity)[LoginViewModel::class.java]
                login.tunnel.enabled = true
                login.tunnel.port = "65536"
                activity.setContent { androidx.compose.material3.MaterialTheme { LoginScreen(viewModel = login) } }
            }
            val port = rule.onNodeWithText(context.getString(R.string.login_tunnel_port))
            for (action in listOf(login::submit, login::testTunnel)) {
                rule.runOnIdle {
                    login.connectionDetailsOpen = false
                    login.tunnel.configurationOpen = false
                }
                port.assertDoesNotExist()
                scenario.onActivity { action(it) }
                port.assertIsFocused().assertIsDisplayed()
                rule.onNodeWithText(context.getString(R.string.login_tunnel_invalid)).assertDoesNotExist()
                rule.runOnIdle { check(!login.isLoggingIn) }
            }
        }
    }

    @Test fun recentServerSummaryKeepsManualPasswordAndConnectionSettingsReachable() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        val app = context.applicationContext as RelaxKonApplication
        val login = SavedLogin("https://desktop-preview.invalid", "desktop-review", Long.MAX_VALUE,
            displayName = "Home server")
        app.container.profiles.upsert(login)
        try {
            ActivityScenario.launch(MainActivity::class.java).use {
                rule.onNodeWithText("Home server").assertIsDisplayed()
                rule.onNodeWithText(context.getString(R.string.login_server_address)).assertDoesNotExist()
                rule.onNodeWithText(context.getString(R.string.login_password), useUnmergedTree = true).assertExists()
                instrumentation.uiAutomation.waitForIdle(300, 5_000)
                File(context.getExternalFilesDir(null), "recent-server-login.png").outputStream().use { out ->
                    instrumentation.uiAutomation.takeScreenshot().compress(Bitmap.CompressFormat.PNG, 100, out)
                }
                rule.onNodeWithText(context.getString(R.string.desktop_connection_settings)).performScrollTo().performClick()
                val address = rule.onNode(hasSetTextAction() and hasText(context.getString(R.string.login_server_address)))
                address.performScrollTo().performClick()
                address.assertIsFocused().performImeAction()
                val account = rule.onNode(hasSetTextAction() and hasText(login.identifier))
                account.assertIsEnabled().assertIsFocused().assertIsDisplayed()
                account.performImeAction()
                val password = rule.onNode(hasSetTextAction() and hasText(context.getString(R.string.login_password)))
                password.assertIsFocused().performTextInput("ui-test-only")
                rule.onNodeWithContentDescription(context.getString(R.string.password_show)).performClick()
                password.performImeAction()
                rule.onNodeWithContentDescription(context.getString(R.string.password_show)).assertExists()
                rule.onNodeWithText(context.getString(R.string.login_action_connect)).assertIsDisplayed()
                password.performTextClearance()
                rule.onNodeWithText(context.getString(R.string.desktop_hide_settings)).performScrollTo().performClick()
                rule.onNodeWithText("Home server").performScrollTo().assertIsDisplayed()
            }
        } finally {
            app.container.profiles.remove(login.serviceId, login.identifier)
        }
    }
}
