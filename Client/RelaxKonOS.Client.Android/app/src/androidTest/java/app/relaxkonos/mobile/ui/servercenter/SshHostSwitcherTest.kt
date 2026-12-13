package app.relaxkonos.mobile.ui.servercenter

import android.graphics.Rect
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.unit.Density
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.test.espresso.Espresso
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.servercenter.ServerHostTarget
import app.relaxkonos.mobile.servercenter.ServerCenterHostKeyObservation
import app.relaxkonos.mobile.servercenter.ServerCenterSshVerification
import app.relaxkonos.mobile.servercenter.ServerHostKeyRecord
import app.relaxkonos.mobile.servercenter.ServerHostTrustRules
import app.relaxkonos.mobile.servercenter.SshFailureReason
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class SshHostSwitcherTest {
    @get:Rule val rule = createComposeRule()
    private fun text(id: Int) = InstrumentationRegistry.getInstrumentation().targetContext.getString(id)

    @Test fun firstKeyReviewCanCancelBackToSwitcherWithoutTrusting() = keyReviewContract(false)
    @Test fun changedKeyShowsBothFingerprintsAndRequiresExplicitConfirmation() = keyReviewContract(true)

    @Test fun tunnelReviewShowsIpv6AlgorithmAndCancelsWithoutTrust() {
        val observation = ServerCenterHostKeyObservation("2001:db8::1", 2200, "ssh-ed25519", byteArrayOf(1, 2, 3))
        var cancelled = false
        rule.setContent { MaterialTheme {
            CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                app.relaxkonos.mobile.ui.common.HostKeyDialog(
                    app.relaxkonos.mobile.servercenter.SshHostKeyReview(observation, null),
                    text(R.string.login_tunnel_trust), onConfirm = { error("Unexpected trust") }, onDismiss = { cancelled = true },
                )
            }
        } }
        rule.onNodeWithText("[2001:db8::1]:2200 · ssh-ed25519").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(observation.groupedFingerprint).performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(text(R.string.login_tunnel_trust)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.runOnIdle { assertTrue(cancelled) }
    }

    @OptIn(ExperimentalTestApi::class)
    @Test fun manageOpensDirectlyAndBackRestoresTheScrolledHostList() {
        val hosts = (1..20).map { index ->
            ServerHostTarget("host-$index", "Host $index", "review-$index.invalid", 22, "review", null, null, null, 0, 0)
        }
        val list = ServerCenterUiState(hosts = hosts)
        val state = mutableStateOf(list)
        rule.setContent { MaterialTheme {
            ServerCenterContent(
                state.value, { state.value = state.value.copy(host = it) }, {}, {}, {}, {}, {},
                onOpenHost = { error("Management must not connect") },
                onManageHost = { id ->
                    val host = hosts.single { it.hostId == id }
                    state.value = list.copy(formMode = ServerCenterFormMode.Manage, selectedHostId = id,
                        host = host.sshHost, user = host.sshUserName, name = host.displayName)
                },
                onAddAndVerify = {}, onVerifyAndOpen = {}, onLeaveManage = { state.value = list },
                onRequestDelete = {}, onRequestForgetPassword = {}, onDismissMessage = {},
                onClose = { error("Back must return to hosts") },
            )
        } }
        rule.onAllNodesWithText(text(R.string.server_center_add_host))[0].performClick()
        rule.waitForIdle()
        rule.onNodeWithText(text(R.string.server_center_ssh_host)).assertIsFocused().assertIsDisplayed()
        val search = rule.onNodeWithText(text(R.string.server_center_search_hosts))
        search.performScrollTo().performTextInput("REVIEW-20　Host 22")
        rule.onAllNodesWithText(text(R.string.server_center_manage_host)).assertCountEquals(1)
        val address = rule.onNodeWithText(text(R.string.server_center_ssh_host))
        address.performScrollTo().performTextInput("draft.example")
        address.performKeyInput { pressKey(Key.Escape) }
        address.assertIsFocused().assertTextContains("draft.example")
        search.assertTextContains("REVIEW-20　Host 22")
        address.performKeyInput { withKeyDown(Key.CtrlLeft) { pressKey(Key.F) } }
        val selection = search.assertIsFocused().fetchSemanticsNode().config[SemanticsProperties.TextSelectionRange]
        assertEquals(TextRange(0, "REVIEW-20　Host 22".length), selection)
        search.performKeyInput { pressKey(Key.Escape) }
        rule.onAllNodesWithText(text(R.string.server_center_manage_host)).assertCountEquals(20)
        address.assertTextContains("draft.example")
        search.performScrollTo().performTextInput("REVIEW-20")
        search.performImeAction()
        rule.onAllNodesWithText(text(R.string.server_center_manage_host)).assertCountEquals(1)
        Espresso.pressBack()
        rule.onAllNodesWithText(text(R.string.server_center_manage_host)).assertCountEquals(20)
        address.assertTextContains("draft.example")
        val manage = rule.onAllNodesWithText(text(R.string.server_center_manage_host))[19]
        manage.performScrollTo().assertIsDisplayed().performClick()
        rule.onNodeWithText("review@review-20.invalid:22").assertIsDisplayed()
        rule.onNodeWithText(text(R.string.server_center_managed_hosts)).assertDoesNotExist()
        Espresso.pressBack()
        rule.onAllNodesWithText(text(R.string.server_center_manage_host))[19].assertIsDisplayed()
    }

    private fun keyReviewContract(changed: Boolean) {
        val observation = ServerCenterHostKeyObservation("review.invalid", 22, "ssh-ed25519", byteArrayOf(9, 8, 7))
        val previous = ServerHostKeyRecord("review.invalid", 22, "ssh-ed25519", "AQID",
            ServerHostTrustRules.fingerprint(byteArrayOf(1, 2, 3)), 1_700_000_000_000)
        val result = if (changed) ServerCenterSshVerification.KeyChanged(observation, previous)
            else ServerCenterSshVerification.NeedsTrust(observation)
        val state = mutableStateOf(ServerCenterUiState(hosts = emptyList(), verification = result))
        var confirmations = 0
        var dismissals = 0
        var switcherClosed = false
        rule.setContent { MaterialTheme {
            SshHostSwitcherContent("current", state.value, true, {}, { switcherClosed = true },
                { confirmations++; state.value = state.value.copy(isVerifying = true) },
                { dismissals++; state.value = state.value.copy(verification = null) })
        } }
        rule.onNodeWithText("review.invalid:22 · ssh-ed25519").performScrollTo().assertIsDisplayed()
        rule.onNodeWithText(observation.groupedFingerprint).performScrollTo().assertIsDisplayed()
        if (changed) {
            rule.onNodeWithText(ServerHostTrustRules.groupedFingerprint(previous.fingerprint)).performScrollTo().assertIsDisplayed()
            rule.onNodeWithText(text(R.string.server_center_host_key_replace_confirm)).performClick()
            rule.onNodeWithText(text(R.string.common_cancel)).assertIsNotEnabled()
            Espresso.pressBack()
            rule.runOnIdle { assertEquals(1, confirmations); assertEquals(0, dismissals); assertFalse(switcherClosed); state.value = state.value.copy(isVerifying = false) }
        }
        rule.onNodeWithText(text(R.string.common_cancel)).performClick()
        rule.onNodeWithText(text(R.string.server_center_switch_host_title)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(if (changed) 1 else 0, confirmations); assertEquals(1, dismissals); assertFalse(switcherClosed) }
    }

    @Test fun missingActivityDisablesTrustButAllowsReturningToHostList() {
        val state = mutableStateOf(ServerCenterUiState(hosts = emptyList(), verification =
            ServerCenterSshVerification.NeedsTrust(ServerCenterHostKeyObservation("review.invalid", 22, "ssh-ed25519", byteArrayOf(1)))))
        var confirmations = 0
        rule.setContent { MaterialTheme {
            SshHostSwitcherContent("current", state.value, false, {}, {}, { confirmations++ },
                { state.value = state.value.copy(verification = null) })
        } }
        rule.onNodeWithText(text(R.string.server_center_trust_and_verify)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsEnabled().performClick()
        rule.onNodeWithText(text(R.string.server_center_switch_host_title)).assertIsDisplayed()
        rule.runOnIdle { assertEquals(0, confirmations) }
    }

    @Test fun largeFontLongListCanSelectLastHostAndStillCancel() {
        InstrumentationRegistry.getInstrumentation().setInTouchMode(true)
        val hosts = (1..25).map { index ->
            ServerHostTarget("host-$index", "Host $index " + "Long name ".repeat(8), "review-$index.invalid", 22, "review", null, null, null, 0, 0)
        }
        var selected: String? = null
        var closed = false
        rule.setContent {
            val density = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(density.density, 1.5f)) { MaterialTheme {
                SshHostSwitcherContent("host-1", ServerCenterUiState(hosts), true, { selected = it }, { closed = true }, {}, {})
            } }
        }
        val search = rule.onNodeWithText(text(R.string.server_center_search_hosts))
        search.performScrollTo().performTextInput("not-a-host")
        rule.onNodeWithText(text(R.string.server_center_no_matching_hosts)).performScrollTo().assertIsDisplayed()
        search.performImeAction()
        rule.onNodeWithText(text(R.string.catalog_clear_search)).performScrollTo().performTouchInput { click() }
        search.assertIsNotFocused()
        rule.onNodeWithText(hosts.first().displayName).assertExists()
        search.performScrollTo().performTextInput("review-25")
        search.performImeAction()
        rule.onNodeWithText(hosts.first().displayName).assertDoesNotExist()
        Espresso.pressBack()
        rule.onNodeWithText(hosts.first().displayName).assertExists()
        rule.runOnIdle { assertFalse(closed); assertNull(selected) }
        search.performScrollTo().performTextInput("REVIEW-25.invalid:22　long")
        rule.onNodeWithText(hosts.first().displayName).assertDoesNotExist()
        rule.runOnIdle { assertNull(selected) }
        rule.onNodeWithText(hosts.last().displayName).performScrollTo().performClick()
        rule.runOnIdle { assertEquals("host-25", selected); assertFalse(closed) }
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsDisplayed().performClick()
        rule.runOnIdle { assertTrue(closed) }
    }

    @Test fun busySwitcherBlocksOutsideTouchAndRestoresDismissalAfterFailure() {
        val state = mutableStateOf(ServerCenterUiState(hosts = emptyList(), isVerifying = true))
        val dismissed = java.util.concurrent.atomic.AtomicInteger()
        rule.setContent { MaterialTheme {
            Text("Parent page")
            SshHostSwitcherContent("current", state.value, true, {}, { dismissed.incrementAndGet() }, {}, {})
        } }
        fun touchOutside() {
            val instrumentation = InstrumentationRegistry.getInstrumentation()
            instrumentation.waitForIdleSync()
            val bounds = Rect()
            Espresso.onView(androidx.test.espresso.matcher.ViewMatchers.isRoot())
                .inRoot(androidx.test.espresso.matcher.RootMatchers.isDialog())
                .check { view, failure ->
                    if (failure != null) throw failure
                    val location = IntArray(2)
                    view.getLocationOnScreen(location)
                    bounds.set(location[0], location[1], location[0] + view.width, location[1] + view.height)
                }
            assertTrue("Dialog must have space above it: $bounds", bounds.top > 24)
            val downTime = SystemClock.uptimeMillis()
            listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP).forEach { action ->
                val event = MotionEvent.obtain(downTime, SystemClock.uptimeMillis(), action, bounds.exactCenterX(), bounds.top - 24f, 0)
                try {
                    event.source = InputDevice.SOURCE_TOUCHSCREEN
                    assertTrue(instrumentation.uiAutomation.injectInputEvent(event, true))
                } finally { event.recycle() }
            }
            rule.waitForIdle()
        }
        touchOutside()
        rule.runOnIdle { assertEquals(0, dismissed.get()); state.value = state.value.copy(isVerifying = false) }
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsEnabled()
        touchOutside()
        rule.waitUntil(5_000) { dismissed.get() == 1 }
        rule.runOnIdle { assertEquals(1, dismissed.get()) }
    }

    @Test fun switchingBlocksCancelAndSystemBackThenRestoresSelection() {
        val state = mutableStateOf(ServerCenterUiState(hosts = listOf(
            ServerHostTarget("other", "Other host", "review.invalid", 22, "review", null, null, null, 0, 0)
        ), isVerifying = true))
        val closed = mutableStateOf(false)
        val selected = mutableListOf<String>()
        rule.setContent { MaterialTheme {
            if (closed.value) Text("Parent page")
            else SshHostSwitcherContent("current", state.value, true, { selected += it }, { closed.value = true }, {}, {})
        } }
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsNotEnabled()
        rule.onNodeWithText(text(R.string.server_center_switching_host)).assertIsDisplayed()
        rule.onAllNodesWithText(text(R.string.server_center_connect)).assertCountEquals(0)
        Espresso.pressBack()
        rule.runOnIdle { assertFalse(closed.value); assertTrue(selected.isEmpty()); state.value = state.value.copy(isVerifying = false, quickManaging = true) }
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsNotEnabled()
        Espresso.pressBack()
        rule.runOnIdle { assertFalse(closed.value); state.value = state.value.copy(quickManaging = false,
            verification = ServerCenterSshVerification.Failed(SshFailureReason.TimedOut)) }
        rule.onNodeWithText(text(R.string.server_center_ssh_failed_timeout)).assertIsDisplayed()
        rule.onNodeWithText(text(R.string.server_center_connect)).performClick()
        rule.runOnIdle { assertEquals(listOf("other"), selected); assertFalse(closed.value) }
        rule.onNodeWithText(text(R.string.common_cancel)).assertIsEnabled()
        Espresso.pressBack()
        rule.onNodeWithText("Parent page").assertIsDisplayed()
    }
}
