package app.relaxkonos.mobile.ui.common

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.SoftwareKeyboardController
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.DirectoryListing
import app.relaxkonos.mobile.core.net.RemoteEntry
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class RemotePathResultsTest {
    @get:Rule val rule = createComposeRule()
    private val context = InstrumentationRegistry.getInstrumentation().targetContext
    private val path = mutableStateOf("/home")
    private var selected: String? = null
    private var keyboardHidden = false
    private val keyboard = object : SoftwareKeyboardController {
        override fun show() { keyboardHidden = false }
        override fun hide() { keyboardHidden = true }
    }

    private fun show(kind: RemotePathKind) {
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                Column(Modifier.size(310.dp, 360.dp)) {
                    val folder = path.value
                    val listing = DirectoryListing(folder, folder, listOf(
                        RemoteEntry("$folder/photo.png", "photo.png", false, 1, null, null),
                        RemoteEntry("$folder/notes.txt", "notes.txt", false, 1, null, null),
                        RemoteEntry("$folder/Pictures", "Pictures", true, null, null, null),
                    ))
                    CompositionLocalProvider(LocalSoftwareKeyboardController provides keyboard) {
                        RemotePathResults(folder, listing, false, kind, { it.endsWith(".png") },
                            R.string.remote_path_empty, { path.value = it }, { selected = it })
                    }
                }
            }
        }
    }

    @Test fun clearingNoMatchesPreservesAllowedTypes() {
        show(RemotePathKind.File)
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("notes")
        rule.onNodeWithText(context.getString(R.string.remote_path_no_matches)).assertIsDisplayed()
        rule.onNodeWithText(context.getString(R.string.catalog_clear_search)).performClick()
        field.assertIsFocused()
        rule.onNodeWithText("notes.txt").assertDoesNotExist()
        rule.onNodeWithText("Pictures").assertIsDisplayed()
        field.performTextInput(" PHOTO ")
        rule.onNodeWithText("photo.png").performClick()
        rule.runOnIdle { assertEquals("/home/photo.png", selected) }
    }

    @Test fun enteringFolderClearsFilterAndDoesNotSelectIt() {
        show(RemotePathKind.Directory)
        val field = rule.onNode(hasSetTextAction())
        field.performTextInput("   ")
        rule.onNodeWithText("Pictures").assertIsDisplayed()
        rule.onNodeWithText("photo.png").assertDoesNotExist()
        field.performTextReplacement("pic")
        rule.runOnIdle { keyboardHidden = false }
        rule.onNodeWithText("Pictures").performClick()
        rule.runOnIdle { org.junit.Assert.assertTrue(keyboardHidden) }
        rule.onNodeWithText(context.getString(R.string.catalog_clear_search)).assertDoesNotExist()
        rule.runOnIdle {
            assertEquals("/home/Pictures", path.value)
            assertEquals(null, selected)
        }
    }
}
