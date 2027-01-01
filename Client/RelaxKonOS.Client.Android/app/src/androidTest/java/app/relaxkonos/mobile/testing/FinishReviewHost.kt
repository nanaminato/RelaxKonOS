package app.relaxkonos.mobile.testing

import androidx.activity.ComponentActivity
import androidx.lifecycle.DefaultLifecycleObserver
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.ViewModelStore
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

// Wait for destruction before ActivityScenario.close() can launch a second,
// intermediate EmptyActivity. On tablets that window can stall test teardown.
internal fun ActivityScenario<ComponentActivity>.finishReviewHost(store: ViewModelStore) {
    val instrumentation = InstrumentationRegistry.getInstrumentation()
    instrumentation.runOnMainSync { store.clear() }
    if (state == Lifecycle.State.DESTROYED) return
    val destroyed = CountDownLatch(1)
    onActivity { host ->
        host.lifecycle.addObserver(object : DefaultLifecycleObserver {
            override fun onDestroy(owner: LifecycleOwner) = destroyed.countDown()
        })
        host.finish()
    }
    check(destroyed.await(15, TimeUnit.SECONDS)) { "Review host did not finish" }
    instrumentation.waitForIdleSync()
}

// Keep the covering activity in the test task. Background launch limits can otherwise
// prevent a stopped host from returning to the foreground on a tablet.
internal fun ComponentActivity.whileReviewHostStopped(checkBackground: () -> Unit) {
    val instrumentation = InstrumentationRegistry.getInstrumentation()
    val stopped = CountDownLatch(1)
    val resumed = CountDownLatch(1)
    val observer = object : DefaultLifecycleObserver {
        override fun onStop(owner: LifecycleOwner) = stopped.countDown()
        override fun onResume(owner: LifecycleOwner) {
            if (stopped.count == 0L) resumed.countDown()
        }
    }
    val monitor = instrumentation.addMonitor(ComponentActivity::class.java.name, null, false)
    try {
        instrumentation.runOnMainSync {
            lifecycle.addObserver(observer)
            startActivity(android.content.Intent(this, ComponentActivity::class.java))
        }
        val cover = checkNotNull(monitor.waitForActivityWithTimeout(5_000))
        try {
            check(stopped.await(5, TimeUnit.SECONDS)) { "Review host did not stop" }
            checkBackground()
        } finally { instrumentation.runOnMainSync { cover.finish() } }
        check(resumed.await(5, TimeUnit.SECONDS)) { "Review host did not resume" }
    } finally {
        instrumentation.removeMonitor(monitor)
        instrumentation.runOnMainSync { lifecycle.removeObserver(observer) }
    }
}
