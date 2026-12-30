package app.relaxkonos.mobile.ui.manage

import android.os.Build
import androidx.test.platform.app.InstrumentationRegistry
import app.relaxkonos.mobile.RelaxKonApplication
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.ServerCertificateTrust

/** Only the isolated test APKs may consume a handoff. A hardware run must use pinned TLS. */
internal class HandoffTransport(private val app: RelaxKonApplication) {
    private val requested = InstrumentationRegistry.getArguments().getString("tabletReview")
    val tablet = requested != null

    init {
        require(if (tablet) requested == "true" && Build.MODEL == "SM-X510" &&
            app.packageName == "app.relaxkonos.mobile.statelesscheck.tablet"
        else app.packageName == "app.relaxkonos.mobile.statelesscheck")
    }

    suspend fun endpoint(port: Int, fingerprint: String?): String {
        require(port in 1024..65535)
        if (!tablet) {
            require(fingerprint == null)
            return "http://10.0.2.2:$port"
        }
        require(fingerprint != null && fingerprint.matches(Regex("[A-F0-9]{64}")))
        val url = "https://127.0.0.1:$port"
        check(app.container.gateway.hostOperatingSystem(url) is ApiResult.Transport)
        val tls = requireNotNull(ServerCertificateTrust.review(url))
        check(tls.fingerprint == fingerprint && tls.previous == null && tls.tunnelBinding == null)
        ServerCertificateTrust.trust(tls)
        return url
    }
}
