package app.relaxkonos.mobile.ui.terminal

import android.annotation.SuppressLint
import android.graphics.Color
import android.webkit.JavascriptInterface
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.viewinterop.AndroidView
import org.json.JSONObject
import java.io.ByteArrayInputStream
import kotlin.math.hypot
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.TerminalSettings
import android.view.MotionEvent

/** This bridge is exposed only to bundled assets; the WebView cannot navigate or fetch remotely. */
internal class TerminalBridge(private val view: WebView) {
    var send: (String) -> Unit = {}
    var resize: (Int, Int) -> Unit = { _, _ -> }
    var active = true
    var reportMatches: (String, Int) -> Unit = { _, _ -> }
    @JavascriptInterface fun matches(query: String, count: Int) {
        view.post { if (active) reportMatches(query, count) }
    }
    @JavascriptInterface fun send(value: String) { view.post { if (active) send.invoke(value) } }
    @JavascriptInterface fun resize(columns: Int, rows: Int) {
        view.post { if (active) resize.invoke(columns, rows) }
    }
}

@SuppressLint("SetJavaScriptEnabled")
internal class XtermView(context: android.content.Context) : WebView(context) {
    val bridge = TerminalBridge(this)
    private var ready = false
    var onReady: () -> Unit = {}
    /** Pinch stepper shared with the Compose palette; +1 shrinks, -1 enlarges. */
    var onZoom: (Int) -> Unit = { _ -> }
    private val zoom = PinchZoomTracker()
    private var applied = ""
    private var output = ""
    private var fontSize = 13f
    private var online = false
    private var search = ""
    private var index = 0
    private var appearance: TerminalSettings? = null
    private var appliedAppearance: TerminalSettings? = null

    init {
        setBackgroundColor(Color.rgb(16, 24, 32))
        settings.javaScriptEnabled = true
        settings.allowFileAccess = false
        settings.allowContentAccess = false
        settings.blockNetworkLoads = true
        addJavascriptInterface(bridge, "NativeTerminal")
        webViewClient = object : WebViewClient() {
            override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest) = true
            @Suppress("DEPRECATION")
            override fun shouldOverrideUrlLoading(view: WebView, url: String) = true
            override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse {
                val uri = request.url
                val name = uri.path.orEmpty().removePrefix("/terminal/")
                if (uri.scheme != "https" || uri.host != "terminal.local" ||
                    name !in setOf("index.html", "terminal.js", "xterm.js", "addon-fit.js", "xterm.css")) {
                    return WebResourceResponse("text/plain", "UTF-8", 403, "Forbidden", emptyMap(), ByteArrayInputStream(byteArrayOf()))
                }
                val type = when { name.endsWith(".html") -> "text/html"; name.endsWith(".css") -> "text/css"; else -> "application/javascript" }
                return WebResourceResponse(type, "UTF-8", context.assets.open("terminal/$name"))
            }
            override fun onPageFinished(view: WebView, url: String) {
                if (!bridge.active) return
                ready = true
                flush()
                // Page load completion precedes Chromium's first composited frame.
                // Keep the Compose output placeholder until that frame can actually be drawn.
                postVisualStateCallback(0, object : WebView.VisualStateCallback() {
                    override fun onComplete(requestId: Long) {
                        if (bridge.active) onReady()
                    }
                })
            }
        }
        loadUrl("https://terminal.local/terminal/index.html")
    }

    fun update(value: String, size: Float, connected: Boolean, query: String = "", matchIndex: Int = 0,
        appearance: TerminalSettings? = null) {
        this.appearance = appearance
        search = query
        index = matchIndex
        output = value
        fontSize = size
        online = connected
        flush()
    }

    private fun flush() {
        if (!ready) return
        val reset = !output.startsWith(applied)
        val delta = if (reset) output else output.substring(applied.length)
        applied = output
        val latestLabel = JSONObject.quote(context.getString(R.string.terminal_latest_output))
        if (appearance != appliedAppearance) {
            val palette = appearance?.let {
                JSONObject().put("background", it.backgroundColor).put("foreground", it.foregroundColor)
                    .put("cursor", it.cursorColor).put("cursorAccent", it.backgroundColor)
            }
            evaluateJavascript("window.setTerminalPalette($palette)", null)
            appliedAppearance = appearance
        }
        evaluateJavascript("window.updateTerminal(${JSONObject.quote(delta)},$reset,$fontSize,$online,$latestLabel,${JSONObject.quote(search)},$index)", null)
    }

    override fun onTouchEvent(event: MotionEvent): Boolean {
        // Let the terminal handle its own vertical gesture instead of an outer Compose container.
        if (event.actionMasked == MotionEvent.ACTION_DOWN) parent?.requestDisallowInterceptTouchEvent(true)
        when (event.actionMasked) {
            MotionEvent.ACTION_POINTER_DOWN -> if (event.pointerCount == 2) zoom.start(twoFingerSpan(event))
            MotionEvent.ACTION_MOVE -> if (event.pointerCount == 2) {
                val step = zoom.update(twoFingerSpan(event))
                if (step != 0) onZoom(step)
            }
            MotionEvent.ACTION_POINTER_UP -> zoom.reset()
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> zoom.reset()
        }
        val handled = super.onTouchEvent(event)
        if (event.actionMasked == MotionEvent.ACTION_UP || event.actionMasked == MotionEvent.ACTION_CANCEL)
            parent?.requestDisallowInterceptTouchEvent(false)
        return handled
    }

    private fun twoFingerSpan(event: MotionEvent): Float =
        if (event.pointerCount < 2) 0f
        else hypot(event.getX(0) - event.getX(1), event.getY(0) - event.getY(1))

    fun release() {
        onReady = {}
        bridge.active = false
        removeJavascriptInterface("NativeTerminal")
        stopLoading()
        destroy()
    }
}

@Composable
internal fun XtermTerminal(sessionId: String, output: String, fontSize: Float, connected: Boolean,
    onSend: (String) -> Unit, onResize: (Int, Int) -> Unit, modifier: Modifier = Modifier,
    appearance: TerminalSettings? = null, onZoom: (Int) -> Unit = {}, query: String = "", matchIndex: Int = 0, onMatches: (Int) -> Unit = {}) {
    key(sessionId) {
        var initialized by remember { mutableStateOf(false) }
        Box(modifier.clipToBounds()) {
            AndroidView(factory = { XtermView(it).apply { onReady = { initialized = true } } }, modifier = Modifier.fillMaxSize().clipToBounds(),
                onRelease = { it.release() }, update = {
                    it.bridge.send = onSend
                    it.bridge.resize = onResize
                    it.onZoom = onZoom
                    it.bridge.reportMatches = { text, count -> if (text == query) onMatches(count) }
                    it.update(output, fontSize, connected, query, matchIndex, appearance)
                })
            if (!initialized) TerminalLoading()
        }
    }
}
