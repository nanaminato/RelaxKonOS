package app.relaxkonos.mobile.ui.more

import android.app.LocaleManager
import android.os.Build
import androidx.activity.compose.setContent
import androidx.appcompat.app.AppCompatDelegate
import androidx.compose.foundation.rememberScrollState
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import androidx.test.runner.lifecycle.ActivityLifecycleCallback
import androidx.test.runner.lifecycle.ActivityLifecycleMonitorRegistry
import androidx.test.runner.lifecycle.Stage
import app.relaxkonos.mobile.MainActivity
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.layout.LayoutState
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import app.relaxkonos.mobile.ui.nav.MoreDestination
import app.relaxkonos.mobile.ui.nav.Routes
import app.relaxkonos.mobile.ui.nav.ShellViewModel
import app.relaxkonos.mobile.ui.theme.AppLanguage
import app.relaxkonos.mobile.ui.theme.AppearancePreferences
import app.relaxkonos.mobile.ui.theme.RelaxKonOSTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import java.util.concurrent.atomic.AtomicInteger

class AppearanceLanguageTest {
    @get:Rule val rule = createEmptyComposeRule()

    @Test fun languageChangeRecreatesSettingsAndPreservesTheSelectedPage() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext.applicationContext as RelaxKonApplication
        val appearance = app.container.appearance
        val original = appearance.language
        val monitor = ActivityLifecycleMonitorRegistry.getInstance()
        // AppCompat no longer has a live activity delegate after the scenario closes.
        val restoreLocales: () -> Unit = if (Build.VERSION.SDK_INT >= 33) {
            val manager = app.getSystemService(LocaleManager::class.java)
            val before = manager.applicationLocales
            val restore = {
                manager.applicationLocales = before
                assertEquals(before, manager.applicationLocales)
            }
            restore
        } else {
            val before = AppCompatDelegate.getApplicationLocales()
            val restore = { AppCompatDelegate.setApplicationLocales(before) }
            restore
        }
        val creations = AtomicInteger()
        // Substitute the signed-in shell before the first frame, without a server session.
        val callback = ActivityLifecycleCallback { activity, stage ->
            if (activity is MainActivity && stage == Stage.CREATED) {
                val navigator = ViewModelProvider(activity)[ShellViewModel::class.java].navigator
                if (creations.getAndIncrement() == 0) navigator.select(Routes.MORE)
                activity.setContent {
                    CompositionLocalProvider(LocalAppContainer provides app.container) {
                        RelaxKonOSTheme(appearance.colorMode, appearance.highContrast) {
                            MoreDestination(navigator, LayoutState.Compact, rememberScrollState(), {}, {}, {}, {})
                        }
                    }
                }
            }
        }
        instrumentation.runOnMainSync { monitor.addLifecycleCallback(callback) }
        try {
            ActivityScenario.launch(MainActivity::class.java).use { scenario ->
                var entry = ""
                scenario.onActivity {
                    entry = it.getString(R.string.more_appearance)
                }
                rule.onNode(hasText(entry) and hasClickAction()).performScrollTo().performClick()
                val languages = listOf(
                    Triple(AppLanguage.Chinese, "简体中文", "语言"),
                    Triple(AppLanguage.Japanese, "日本語", "言語"),
                    Triple(AppLanguage.English, "English", "Language"),
                )
                for ((language, name, heading) in languages) {
                    val previous = creations.get()
                    val current = rule.runOnIdle { appearance.language }
                    rule.onNodeWithText(name).performScrollTo().performClick()
                    if (current != language) rule.waitUntil(10000) { creations.get() > previous }
                    rule.waitForIdle()
                    rule.onNodeWithText(heading).assertExists()
                    rule.onNodeWithText(name).assertIsSelected()
                    scenario.onActivity {
                        assertEquals(language, appearance.language)
                        assertEquals(language.tag, AppearancePreferences(app).languageTag)
                        assertEquals(heading, it.getString(R.string.appearance_language))
                        assertEquals(Routes.MORE_APPEARANCE, ViewModelProvider(it)[ShellViewModel::class.java].navigator.route)
                    }
                }
                var back = ""
                scenario.onActivity { back = it.getString(R.string.common_back) }
                rule.onNodeWithContentDescription(back).performClick()
                rule.waitForIdle()
                scenario.onActivity {
                    assertEquals(Routes.MORE, ViewModelProvider(it)[ShellViewModel::class.java].navigator.route)
                }
            }
        } finally {
            instrumentation.runOnMainSync {
                monitor.removeLifecycleCallback(callback)
                appearance.setLanguage(original)
                restoreLocales()
                assertEquals(original.tag, AppearancePreferences(app).languageTag)
            }
        }
    }
}
