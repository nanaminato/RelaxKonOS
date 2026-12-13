package app.relaxkonos.mobile.ui.files

import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.CloudConnection
import app.relaxkonos.mobile.core.net.CloudDirectory
import app.relaxkonos.mobile.core.net.CloudEntry
import app.relaxkonos.mobile.ui.theme.ColorMode
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class CloudBrowserDialogTest {
    @get:Rule val rule = createComposeRule()
    private fun label(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)
    private fun click(text: String) {
        rule.onNode(hasScrollToIndexAction()).performScrollToNode(hasText(text))
        rule.onNodeWithText(text).performClick()
        rule.waitForIdle()
    }

    @Test fun failedPageRetriesSameCursorAndBackRestoresTheParentPage() {
        val calls = mutableListOf<Pair<String, String?>>()
        var exits = 0
        var downloads = 0
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Light, false) {
                CloudDirectoryDialog(CloudConnection("one", "Work", "s3", false), false, null, { exits++ },
                    fetch = { ref, cursor ->
                        calls.add(ref to cursor)
                        when {
                            ref == "folder/opaque" -> CloudDirectory(emptyList(), null)
                            cursor == null -> CloudDirectory(listOf(CloudEntry("a", "one.txt", false, 1)), "x+y/=")
                            calls.size == 2 -> null
                            else -> CloudDirectory(listOf(CloudEntry("folder/opaque", "Reports", true, null)), null)
                        }
                    }, upload = { error("Read-only") }, download = { downloads++ })
            }
        }
        rule.onNodeWithText(label(R.string.cloud_upload)).assertDoesNotExist()
        click(label(R.string.cloud_next_page))
        rule.onNodeWithText("one.txt").assertIsDisplayed()
        rule.onNodeWithText(label(R.string.cloud_read_retry)).performClick()
        click("Reports")
        rule.onNodeWithText(label(R.string.cloud_empty)).assertIsDisplayed()
        Espresso.pressBack()
        rule.waitForIdle()
        rule.onNodeWithText("Reports").assertIsDisplayed()
        click(label(R.string.cloud_previous_page))
        rule.onNodeWithText("one.txt").assertIsDisplayed()
        rule.runOnIdle {
            assertEquals(listOf("" to null, "" to "x+y/=", "" to "x+y/=", "folder/opaque" to null,
                "" to "x+y/=", "" to null), calls)
            assertEquals(0, exits)
            assertEquals(0, downloads)
        }
    }

    @Test fun returningToLongDirectoryRestoresScrollAndTransferTargets() {
        val entries = (1..40).map { CloudEntry("id$it", "Folder $it", true, null) }
        var uploaded: String? = null
        var downloaded: String? = null
        rule.setContent {
            RelaxKonOSTheme(ColorMode.Dark, true) {
                CloudDirectoryDialog(CloudConnection("two", "Personal", "webdav", true), false, null, {},
                    fetch = { ref, _ -> CloudDirectory(if (ref.isEmpty()) entries else
                        listOf(CloudEntry("opaque", "note.txt", false, 2)), null) },
                    upload = { uploaded = it }, download = { downloaded = it.reference })
            }
        }
        click("Folder 36")
        click(label(R.string.cloud_upload))
        click("note.txt")
        click(label(R.string.cloud_parent))
        rule.onNodeWithText("Folder 36").assertIsDisplayed()
        rule.runOnIdle {
            assertEquals("id36", uploaded)
            assertEquals("opaque", downloaded)
        }
    }
}
