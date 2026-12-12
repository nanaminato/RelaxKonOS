package app.relaxkonos.mobile.ui.files

import androidx.activity.compose.BackHandler
import androidx.compose.material3.Text
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.data.UploadStage
import app.relaxkonos.mobile.data.UploadState
import androidx.test.espresso.Espresso
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class FilesNavigationTest {
    @get:Rule val rule = createComposeRule()

    @Test fun progressShowsPercentOnlyDuringMeasuredTransfer() {
        val transfer = mutableStateOf(UploadState("sample.txt", UploadStage.Uploading, 25, 0, 100, loginId = "login"))
        rule.setContent {
            FileUploadProgress("login", transfer.value, emptyList(), false, {}, {}, {}, {}, {})
        }
        rule.onNodeWithText("25%", substring = true).assertIsDisplayed()
        rule.runOnIdle { transfer.value = transfer.value.copy(resynchronising = true) }
        rule.onNodeWithText("%", substring = true).assertDoesNotExist()
        rule.runOnIdle { transfer.value = transfer.value.copy(resynchronising = false, totalBytes = null) }
        rule.onNodeWithText(android.text.format.Formatter.formatFileSize(InstrumentationRegistry.getInstrumentation().targetContext, 25L)).assertIsDisplayed()
        rule.onNodeWithText("%", substring = true).assertDoesNotExist()
        rule.runOnIdle { transfer.value = transfer.value.copy(stage = UploadStage.Committing, totalBytes = 25) }
        rule.onNodeWithText("%", substring = true).assertDoesNotExist()
    }

    @Test fun switchingLoginHidesOldProgressAndCancelUntilANewTransferStarts() {
        val login = mutableStateOf("first")
        val transfer = mutableStateOf(UploadState("private.txt", UploadStage.Uploading, 10, 0, 100, loginId = "first"))
        val cancel = InstrumentationRegistry.getInstrumentation().targetContext.getString(R.string.common_cancel)
        var cancellations = 0
        rule.setContent {
            FileUploadProgress(login.value, transfer.value, emptyList(), false, {}, {}, {}, {}, { cancellations++ })
        }
        rule.onNodeWithText("private.txt").assertIsDisplayed()
        rule.onNodeWithText(cancel).assertIsDisplayed()
        rule.runOnIdle { login.value = "next" }
        rule.onNodeWithText("private.txt").assertDoesNotExist()
        rule.onNodeWithText(cancel).assertDoesNotExist()
        rule.runOnIdle {
            assertEquals(0, cancellations)
            transfer.value = transfer.value.copy(fileName = "new.txt", loginId = login.value)
        }
        rule.onNodeWithText("new.txt").assertIsDisplayed()
        rule.onNodeWithText(cancel).performClick()
        rule.runOnIdle { assertEquals(1, cancellations) }
    }

    @Test fun selectionConsumesBackBeforeDirectoryNavigationAndAtRoot() {
        val selecting = mutableStateOf(true)
        val busy = mutableStateOf(true)
        val canGoUp = mutableStateOf(true)
        var selectionsClosed = 0
        var ups = 0
        var exits = 0
        rule.setContent {
            BackHandler { exits++ }
            FilesDirectoryBackHandler(canGoUp.value, busy.value, selecting.value,
                { selectionsClosed++; selecting.value = false }, { ups++; canGoUp.value = false })
            Text("Selected files")
        }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(0, selectionsClosed); assertEquals(0, ups); busy.value = false }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, selectionsClosed); assertEquals(0, ups); assertEquals(0, exits) }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); selecting.value = true }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(2, selectionsClosed); assertEquals(0, exits) }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, exits) }
    }

    @Test fun systemBackRespectsMutationThenGoesUpAndFallsThroughAtRoot() {
        val canGoUp = mutableStateOf(true)
        val busy = mutableStateOf(true)
        var ups = 0
        var exits = 0
        rule.setContent {
            BackHandler { exits++ }
            FilesDirectoryBackHandler(canGoUp.value, busy.value, false, {}) { ups++; canGoUp.value = false }
            Text("File browser")
        }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(0, ups); assertEquals(0, exits); busy.value = false }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); assertEquals(0, exits) }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); assertEquals(1, exits); busy.value = true }
        Espresso.pressBackUnconditionally()
        rule.runOnIdle { assertEquals(1, ups); assertEquals(1, exits) }
    }
}
