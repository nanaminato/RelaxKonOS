package app.relaxkonos.mobile.ui.connect

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.width
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.servercenter.SshCredentialKind
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import kotlin.math.abs

class LoginTunnelControlsTest {
    @get:Rule val rule = createComposeRule()

    @Test fun wrappedCheckboxLabelIsCenteredAndClickable() {
        val checked = mutableStateOf(false)
        val label = "SSH 使用与 Server 相同的用户名和密码"
        rule.setContent {
            MaterialTheme {
                Box(Modifier.width(220.dp)) {
                    LoginCheckboxRow(checked.value, label, true) { checked.value = it }
                }
            }
        }
        val checkbox = rule.onNodeWithTag("login-checkbox-control", useUnmergedTree = true).fetchSemanticsNode().boundsInRoot
        val text = rule.onNodeWithTag("login-checkbox-label", useUnmergedTree = true).fetchSemanticsNode().boundsInRoot
        assertTrue("Wrapped text and checkbox must have the same vertical center", abs(checkbox.center.y - text.center.y) < 1f)
        rule.onNodeWithText(label).performClick()
        rule.runOnIdle { assertTrue(checked.value) }
    }

    @Test fun invalidPortStaysVisibleUntilCorrected() {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val tunnel = LoginTunnelController(app.container)
        rule.setContent {
            MaterialTheme {
                androidx.compose.foundation.layout.Column {
                    TunnelConfiguration(tunnel, "server-user", enabled = true)
                }
            }
        }
        val port = rule.onNodeWithText(app.getString(R.string.login_tunnel_port))
        val hint = rule.onNodeWithText(app.getString(R.string.login_tunnel_invalid_port))
        val collapse = rule.onNodeWithText(app.getString(R.string.common_collapse))
        for (value in listOf("", "0", "65536", "abc", "999999999999")) {
            port.performTextReplacement(value)
            hint.assertIsDisplayed()
            collapse.assertIsNotEnabled()
        }
        for (value in listOf("1", "65535")) {
            port.performTextReplacement(value)
            hint.assertDoesNotExist()
            collapse.assertIsEnabled()
        }
    }

    @Test fun collapsedTunnelShowsOnlyTheCurrentEndpointAndKeepsTheDraft() {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val tunnel = LoginTunnelController(app.container)
        rule.setContent {
            MaterialTheme {
                androidx.compose.foundation.layout.Column {
                    TunnelConfiguration(tunnel, "server-user", enabled = true)
                }
            }
        }
        rule.onNodeWithText("@:22").assertDoesNotExist()
        rule.onNodeWithText(app.getString(R.string.login_tunnel_host)).performClick().performImeAction()
        rule.onNodeWithText(app.getString(R.string.login_tunnel_port)).assertIsFocused()
        rule.runOnIdle {
            tunnel.host = "2001:db8::5"
            tunnel.userName = "ssh-user"
            tunnel.secret = "draft-only"
        }
        val collapse = rule.onNodeWithText(app.getString(R.string.common_collapse))
        collapse.performClick()
        rule.onNodeWithText("ssh-user@[2001:db8::5]:22").assertIsDisplayed()
        rule.onNodeWithText("draft-only").assertDoesNotExist()
        rule.onNodeWithText(app.getString(R.string.login_tunnel_configure)).performClick()
        rule.runOnIdle { assertEquals("draft-only", tunnel.secret) }
        rule.onNodeWithText("ssh-user@[2001:db8::5]:22").assertDoesNotExist()
        rule.runOnIdle { tunnel.setReuseServerCredentials(true) }
        collapse.performClick()
        rule.onNodeWithText("server-user@[2001:db8::5]:22").assertIsDisplayed()
    }

    @Test fun changingAuthenticationClearsOnlyTheTemporaryCredentialFields() {
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val tunnel = LoginTunnelController(app.container)
        rule.setContent {
            MaterialTheme {
                androidx.compose.foundation.layout.Column {
                    TunnelCredentialFields(tunnel, enabled = true)
                }
            }
        }
        val mode = rule.onNodeWithText(app.getString(R.string.login_tunnel_key))
        val password = rule.onNodeWithText(app.getString(R.string.server_center_ssh_password))
        val key = rule.onNodeWithText(app.getString(R.string.login_tunnel_private_key))
        password.performTextInput("sample")
        mode.performClick()
        key.assertIsDisplayed()
        password.assertDoesNotExist()
        rule.runOnIdle { assertNull(tunnel.enteredCredential(charArrayOf())) }
        key.performTextInput("key sample")
        rule.onNodeWithText(app.getString(R.string.login_tunnel_passphrase)).performTextInput("phrase")
        mode.performClick()
        password.assertIsDisplayed()
        key.assertDoesNotExist()
        rule.runOnIdle {
            assertEquals("", tunnel.secret)
            assertEquals("", tunnel.passphrase)
            assertNull(tunnel.enteredCredential(charArrayOf()))
        }
    }

    @Test fun reuseUsesServerIdentityAndPasswordWithoutMutatingInput() {
        rule.setContent { MaterialTheme { androidx.compose.material3.Text("SSH credentials") } }
        val app = InstrumentationRegistry.getInstrumentation().targetContext.applicationContext as RelaxKonApplication
        val tunnel = LoginTunnelController(app.container)
        rule.runOnIdle {
            tunnel.host = "example.com"; tunnel.userName = "ssh-user"
            tunnel.choosePrivateKey(true)
            tunnel.secret = "private-key"; tunnel.passphrase = "key-passphrase"
            tunnel.setReuseServerCredentials(true)
            assertFalse(tunnel.usePrivateKey)
            assertEquals("", tunnel.secret)
            assertEquals("server-user", tunnel.profile("http://127.0.0.1:5000", "server-user").userName)
            val sharedProfile = tunnel.profile("http://127.0.0.1:5000", "server-user")
            tunnel.select(sharedProfile)
            assertTrue("Saved shared profiles must restore the single-vault login path", tunnel.useServerCredentials)
            val password = "shared-password".toCharArray()
            val credential = tunnel.enteredCredential(password)!!
            assertEquals(SshCredentialKind.Password, credential.kind)
            assertArrayEquals(password, credential.secret)
            credential.clear()
            assertEquals("shared-password", String(password))
            password.fill('\u0000')
            try {
                tunnel.enteredCredential(charArrayOf())
                fail("Missing Server password must be rejected")
            } catch (error: LoginTunnelFailure) {
                assertEquals(R.string.login_tunnel_server_password_required, error.messageResource)
            }
            tunnel.setReuseServerCredentials(false)
            tunnel.userName = "ssh-user"
            tunnel.secret = "independent-password"
            assertEquals("ssh-user", tunnel.profile("http://127.0.0.1:5000", "server-user").userName)
            val independent = tunnel.enteredCredential(charArrayOf())!!
            assertEquals("independent-password", String(independent.secret))
            independent.clear()
            tunnel.secret = ""
        }
    }
}
