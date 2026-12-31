package app.relaxkonos.mobile.testing

import android.os.Bundle
import android.os.SystemClock
import android.view.accessibility.AccessibilityNodeInfo
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assume.assumeTrue
import java.util.UUID

/** API 35 disposable AVD only. The caller discards the entire AVD after the run. */
internal class IsolatedDocumentPicker {
    private val instrumentation = InstrumentationRegistry.getInstrumentation()
    private val automation get() = instrumentation.uiAutomation
    private val packages = setOf("com.android.documentsui", "com.google.android.documentsui")
    private val name = "review-" + UUID.randomUUID()

    init {
        assumeTrue(InstrumentationRegistry.getArguments().getString("disposablePicker") == "true")
        check(instrumentation.targetContext.packageName == "app.relaxkonos.mobile.statelesscheck")
        check(android.os.Build.VERSION.SDK_INT == 35 && android.os.Build.HARDWARE == "ranchu")
    }

    class Endpoints(val id: String, val source: String, val target: String, val token: String)

    fun endpoints(kind: String): Endpoints {
        require(kind in setOf("guardian", "subscription"))
        val input = java.io.File(instrumentation.targetContext.filesDir, "$kind-picker")
        val parts = input.readText().trim().split(' ')
        check(input.delete() && parts.size == 4)
        val (id, source, target, grant) = parts
        require(UUID.fromString(id).toString() == id && grant.matches(Regex("[0-9a-f]{32}")))
        val ports = listOf(source, target).map { it.toInt() }
        require(ports.distinct().size == 2 && ports.all { it in 1024..65535 })
        return Endpoints(id, "http://10.0.2.2:${ports[0]}", "http://10.0.2.2:${ports[1]}", "review-$grant")
    }

    private fun await(label: String, condition: () -> Boolean) {
        val end = SystemClock.elapsedRealtime() + 12_000
        while (!condition()) {
            check(SystemClock.elapsedRealtime() < end) { "Timed out waiting for $label" }
            SystemClock.sleep(100)
        }
    }

    private fun find(label: String, predicate: (AccessibilityNodeInfo) -> Boolean): AccessibilityNodeInfo {
        fun search(node: AccessibilityNodeInfo): AccessibilityNodeInfo? {
            if (node.isVisibleToUser && node.isEnabled && predicate(node)) return node
            for (i in 0 until node.childCount) {
                search(node.getChild(i) ?: continue)?.let { return it }
            }
            return null
        }
        var match: AccessibilityNodeInfo? = null
        await(label) {
            match = automation.rootInActiveWindow?.takeIf { it.packageName?.toString() in packages }?.let(::search)
            match != null
        }
        return checkNotNull(match)
    }

    private fun returned() = await("return to test app") {
        automation.rootInActiveWindow?.packageName == instrumentation.targetContext.packageName
    }

    fun save(suggested: String) {
        val field = find("suggested filename") { it.isEditable && it.text?.toString() == suggested }
        val filename = name + "." + suggested.substringAfterLast('.')
        check(field.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, Bundle().apply {
            putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, filename)
        }))
        find("unique filename") { it.isEditable && it.text?.toString() == filename }
        val original = automation.serviceInfo.flags
        try {
            automation.serviceInfo = automation.serviceInfo.apply {
                flags = flags or android.accessibilityservice.AccessibilityServiceInfo.FLAG_REPORT_VIEW_IDS
            }
            val save = find("system save button") { it.viewIdResourceName == "android:id/button1" && it.isClickable }
            check(save.performAction(AccessibilityNodeInfo.ACTION_CLICK))
        } finally {
            automation.serviceInfo = automation.serviceInfo.apply { flags = original }
        }
        returned()
    }

    fun open(extension: String) {
        val file = find("exported document") { it.text?.toString() == "$name.$extension" }
        val row = generateSequence(file) { it.parent }.first { it.isClickable }
        check(row.performAction(AccessibilityNodeInfo.ACTION_CLICK))
        returned()
    }
}
