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
