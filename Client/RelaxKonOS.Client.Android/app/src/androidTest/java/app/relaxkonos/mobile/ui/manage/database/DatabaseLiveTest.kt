package app.relaxkonos.mobile.ui.manage.database

import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.lifecycle.ViewModelProvider
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.servercenter.ServerConnectionIdentityRules
import app.relaxkonos.mobile.ui.common.LocalAppContainer
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test

class DatabaseLiveTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()

    @Test fun readBothCatalogsThroughTheWorkspace() {
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(args.containsKey("databaseHandoffPort"))
        val port = requireNotNull(args.getString("databaseHandoffPort")).toInt()
        require(port in 1024..65535)
        val app = rule.activity.application as RelaxKonApplication
        val loopback = args.getString("useTestLoopback") == "true"
        val testPackage = "app.relaxkonos.mobile.statelesscheck"
        require(app.packageName == if (loopback) "$testPackage.tablet" else testPackage)
        val input = File(app.filesDir, "database-handoff")
        val password = input.readText().toCharArray()
        check(input.delete())
        val session = app.container.session
        try {
            runBlocking {
                val host = if (loopback) "127.0.0.1" else "10.0.2.2"
                val address = ServerConnectionIdentityRules.direct("http://$host:$port")
                check(session.login(address, "rktest", password) {} is ApiResult.Success)
            }
        } finally { password.fill('\u0000') }
        try {
            rule.setContent {
                CompositionLocalProvider(LocalAppContainer provides app.container) {
                    MaterialTheme { DatabaseScreen(onBack = { error("Unexpected exit") }) }
                }
            }
            val model = rule.runOnIdle { ViewModelProvider(rule.activity)[DatabaseViewModel::class.java] }
            fun ready() {
                rule.waitUntil(15000) { !model.state.busy && model.state.owner != null }
                rule.waitForIdle()
                check(model.state.error == null) { "Database error " + model.state.error }
            }
            fun label(id: Int) = rule.onNodeWithText(app.getString(id))
            fun select(row: DatabaseInstance) {
                val index = model.state.inventory!!.rows.indexOf(row)
                rule.onNode(hasScrollToIndexAction()).performScrollToIndex(index + 1)
                rule.onNodeWithTag("database-row-$index").performScrollTo().performClick()
            }
            for (engine in DatabaseEngine.entries) {
                if (engine == DatabaseEngine.MySql) label(R.string.database_mysql).performClick()
                ready()
                check(model.state.engine == engine && model.state.selected == null &&
                    model.state.connection == null && model.state.objects == null)
                val rows = requireNotNull(model.state.inventory).rows
                select(rows.single { it.credential == "keyUnavailable" })
                label(R.string.database_key).assertIsDisplayed()
                label(R.string.database_test).assertDoesNotExist()
                rule.runOnUiThread { rule.activity.onBackPressedDispatcher.onBackPressed() }
                select(rows.single { it.source == "nativeService" && it.canTest })
                label(R.string.database_read).assertDoesNotExist()
                label(R.string.database_test).performScrollTo().performClick()
                ready()
                check(model.state.connection != null && model.state.objects == null)
                label(R.string.database_read).performScrollTo().performClick()
                ready()
                val expected = if (engine == DatabaseEngine.PostgreSql) "public.acceptance" else "sample"
                val table = requireNotNull(model.state.objects).rows.single()
                check(table.kind == "table" && table.name == expected)
                rule.onNode(hasScrollToIndexAction()).performScrollToIndex(2)
                rule.onNodeWithText(expected).assertIsDisplayed()
            }
            runBlocking { session.logout() }
            rule.waitUntil(5000) { model.state == DatabaseState() }
            rule.onNodeWithText("sample").assertDoesNotExist()
        } finally {
            if (app.container.activeSession != null) runBlocking { session.logout() }
        }
    }
}
