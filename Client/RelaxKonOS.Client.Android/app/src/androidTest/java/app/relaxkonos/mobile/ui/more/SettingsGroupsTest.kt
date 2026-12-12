package app.relaxkonos.mobile.ui.more

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.nav.MobileNavigator
import app.relaxkonos.mobile.ui.nav.Routes
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class SettingsGroupsTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    @Test fun selectionTracksDetailsAndProxyFollowsCapability() {
        val navigator = MobileNavigator(Routes.MORE)
        val proxy = mutableStateOf(false)
        rule.setContent {
            MaterialTheme {
                Column(Modifier.width(320.dp).verticalScroll(rememberScrollState())) {
                    SettingsGroups(navigator.route, proxy.value, navigator::openSettings)
                }
            }
        }
        fun row(id: Int) = rule.onNodeWithText(rule.activity.getString(id))
        row(R.string.proxy_title).assertDoesNotExist()
        row(R.string.more_appearance).performScrollTo().assertIsNotSelected().performClick()
        rule.runOnIdle { assertEquals(Routes.MORE_APPEARANCE, navigator.route) }
        row(R.string.more_appearance).assertIsSelected()
        row(R.string.host_settings_title).performScrollTo().performClick()
        rule.runOnIdle { navigator.openSettings(Routes.MORE_SERVER_HTTPS); proxy.value = true }
        row(R.string.more_appearance).assertIsNotSelected()
        row(R.string.host_settings_title).performScrollTo().assertIsSelected()
        rule.runOnIdle { navigator.pop(); assertEquals(Routes.MORE_HOST_SETTINGS, navigator.route) }
        row(R.string.host_settings_title).assertIsSelected()
        row(R.string.proxy_title).performScrollTo().performClick()
        rule.runOnIdle { assertEquals(Routes.MORE_NETWORK, navigator.route) }
        row(R.string.proxy_title).assertIsSelected()
        row(R.string.more_about).performScrollTo().performClick()
        rule.runOnIdle {
            assertEquals(Routes.MORE_ABOUT, navigator.route)
            navigator.pop()
            assertEquals(Routes.MORE, navigator.route)
        }
        row(R.string.more_about).assertIsNotSelected()
    }
}
