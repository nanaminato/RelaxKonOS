package app.relaxkonos.mobile.ui.nav

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.material3.TextButton
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.test.espresso.Espresso
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.layout.LayoutState
import app.relaxkonos.mobile.core.net.ExecutionEligibility
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class ShellResizeTest {
    @get:Rule val rule = createComposeRule()

    @Test fun resizingNavigationKeepsTheSameWorkspace() {
        val owner = SessionState.Active("test", "https://host", "review", "workspace", setOf(ServerCapabilities.FILES), "linux",
            ExecutionEligibility.Available, userId = "22222222-2222-2222-2222-222222222222", deviceId = "33333333-3333-3333-3333-333333333333", workspaceId = "11111111-1111-1111-1111-111111111111")
        val navigator = MobileNavigator(Routes.FILES)
        val width = mutableStateOf(400)
        var contentWidth = 0f
        var starts = 0
        var stops = 0
        rule.setContent {
            val pixels = LocalWindowInfo.current.containerSize
            val density = minOf(LocalDensity.current.density, pixels.width / 1280f, pixels.height / 800f)
            CompositionLocalProvider(LocalDensity provides Density(density)) {
                RelaxKonOSTheme(ColorMode.Light, false) {
                    Box(Modifier.requiredSize(width.value.dp, 800.dp)) {
                        ShellNavigation(owner, navigator) { layout, modifier ->
                            DisposableEffect(Unit) {
                                starts++
                                onDispose { stops++ }
                            }
                            val file = remember { mutableStateOf<String?>(null) }
                            Column(modifier.onSizeChanged { contentWidth = it.width / density }) {
                                Text("Workspace $layout")
                                FilePanes(navigator, layout == LayoutState.Expanded, owner.sessionInstanceId,
                                    "/home", "", file.value, false,
                                    list = { area, _, open ->
                                        TextButton(modifier = area, onClick = {
                                            file.value = "/home/notes"
                                            open()
                                        }) { Text("Open notes") }
                                    },
                                    detail = { area, _, _ -> Text(file.value ?: "No selection", area) })
                            }
                        }
                    }
                }
            }
        }
        var opened = false
        for ((size, layout) in listOf(400 to "Compact", 620 to "Compact", 720 to "Medium",
            840 to "Medium", 1000 to "Expanded", 1280 to "Expanded", 840 to "Medium", 400 to "Compact")) {
            rule.runOnIdle { width.value = size }
            rule.onNodeWithText("Workspace $layout").assertIsDisplayed()
            if (size == 1280) {
                rule.onNodeWithText("Open notes").performClick()
                rule.onNodeWithText("/home/notes").assertIsDisplayed()
                opened = true
            }
            if (size == 840 && opened) {
                rule.runOnIdle { assertEquals(Routes.FILES_DETAIL, navigator.route) }
                rule.onNodeWithText("Open notes").assertDoesNotExist()
                rule.onNodeWithText("/home/notes").assertIsDisplayed()
            }
            rule.runOnIdle {
                assertEquals("Content at $size occupies $contentWidth dp", layout,
                    app.relaxkonos.mobile.core.layout.layoutStateFor(contentWidth.dp).name)
                assertEquals("Workspace recreated at $size", 1, starts)
                assertEquals("Workspace disposed at $size", 0, stops)
            }
        }
        rule.onNodeWithText("/home/notes").assertIsDisplayed()
        rule.runOnIdle { assertEquals(Routes.FILES_DETAIL, navigator.route) }
        Espresso.pressBack()
        rule.onNodeWithText("Open notes").assertIsDisplayed()
        rule.runOnIdle { assertEquals(Routes.FILES, navigator.route) }
    }
}
