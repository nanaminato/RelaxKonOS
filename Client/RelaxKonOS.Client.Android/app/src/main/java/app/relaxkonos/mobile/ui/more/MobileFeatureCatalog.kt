package app.relaxkonos.mobile.ui.more

import androidx.annotation.DrawableRes
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.core.net.ServerCapabilities
import app.relaxkonos.mobile.ui.nav.Routes

/** Shipped native workflows only. Capabilities describe availability, never permission grants. */
data class MobileFeature(
    val title: Int,
    val description: Int,
    @param:DrawableRes val icon: Int,
    val route: String,
    val anyCapabilities: Set<String>,
) {
    fun available(capabilities: Set<String>) = anyCapabilities.isEmpty() || anyCapabilities.any { it in capabilities }
}
object MobileFeatureCatalog {
    val entries = listOf(
        MobileFeature(R.string.nav_files, R.string.help_files, DesktopIcons.navFiles, Routes.FILES, setOf(ServerCapabilities.FILES)),
        MobileFeature(R.string.nav_terminal, R.string.help_terminal, DesktopIcons.navTerminal, Routes.TERMINAL, setOf(ServerCapabilities.TERMINAL)),
        MobileFeature(R.string.operations_title, R.string.operations_subtitle, DesktopIcons.operations, Routes.MANAGE_OPERATIONS, setOf(ServerCapabilities.APPLICATION_DEPLOYMENTS,ServerCapabilities.WEB_SERVER,ServerCapabilities.EVENT_ALERTS,ServerCapabilities.CERTIFICATES,ServerCapabilities.TUNNELS,ServerCapabilities.PROXY,ServerCapabilities.FIREWALL)),
        MobileFeature(R.string.deployments_title, R.string.deployments_subtitle, DesktopIcons.deployments, Routes.MANAGE_DEPLOYMENTS, setOf(ServerCapabilities.APPLICATION_DEPLOYMENTS)),
        MobileFeature(R.string.docker_title, R.string.docker_subtitle, R.drawable.ic_app_docker, Routes.MANAGE_DOCKER, setOf(ServerCapabilities.DOCKER)),
        MobileFeature(R.string.websites_title, R.string.websites_subtitle, DesktopIcons.websites, Routes.MANAGE_WEBSITES, setOf(ServerCapabilities.WEB_SERVER)),
        MobileFeature(R.string.certificates_title, R.string.certificates_subtitle, DesktopIcons.certificates, Routes.MANAGE_CERTIFICATES, setOf(ServerCapabilities.CERTIFICATES)),
        MobileFeature(R.string.tunnels_title, R.string.tunnels_subtitle, DesktopIcons.tunnels, Routes.MANAGE_TUNNELS, setOf(ServerCapabilities.TUNNELS)),
        MobileFeature(R.string.squid_title, R.string.squid_intro, DesktopIcons.proxy, Routes.MANAGE_SQUID, setOf(ServerCapabilities.GATEWAY_PROXY)),
        MobileFeature(R.string.mihomo_title, R.string.mihomo_intro, DesktopIcons.proxy, Routes.MANAGE_PROXY, setOf(ServerCapabilities.PROXY)),
        MobileFeature(R.string.proxy_server_title, R.string.proxy_server_intro, DesktopIcons.proxyServer, Routes.MANAGE_PROXY_SERVER, setOf(ServerCapabilities.PROXY_SERVER)),
        MobileFeature(R.string.database_title, R.string.database_intro, DesktopIcons.database, Routes.MANAGE_DATABASE, setOf(ServerCapabilities.DATABASE)),
        MobileFeature(R.string.smb_title, R.string.smb_intro, DesktopIcons.smb, Routes.MANAGE_SMB, setOf(ServerCapabilities.FILE_SERVICES)),
        MobileFeature(R.string.firewall_title, R.string.firewall_intro, DesktopIcons.firewall, Routes.MANAGE_FIREWALL, setOf(ServerCapabilities.FIREWALL)),
        MobileFeature(R.string.tailscale_title, R.string.tailscale_intro, DesktopIcons.tunnels, Routes.MANAGE_TAILSCALE, setOf(ServerCapabilities.TAILSCALE)),
        MobileFeature(R.string.guardian_title, R.string.guardian_subtitle, DesktopIcons.guardian, Routes.MANAGE_GUARDIAN, setOf(ServerCapabilities.GUARDIAN)),
        MobileFeature(R.string.scripts_title, R.string.scripts_subtitle, DesktopIcons.scripts, Routes.MANAGE_SCRIPTS, setOf(ServerCapabilities.GUARDIAN)),
        MobileFeature(R.string.manage_monitor_title, R.string.manage_monitor_subtitle, DesktopIcons.monitor, Routes.MANAGE_MONITOR, setOf(ServerCapabilities.METRICS)),
        MobileFeature(R.string.manage_processes_title, R.string.manage_processes_subtitle, DesktopIcons.processes, Routes.MANAGE_PROCESSES, setOf(ServerCapabilities.PROCESSES)),
        MobileFeature(R.string.host_settings_title, R.string.host_settings_subtitle, DesktopIcons.hostSettings, Routes.MORE_HOST_SETTINGS, emptySet()),
        MobileFeature(R.string.more_account_security, R.string.more_account_security_subtitle, DesktopIcons.credentials, Routes.MORE_ACCOUNT_SECURITY, emptySet()),
        MobileFeature(R.string.more_connections, R.string.more_connections_subtitle, DesktopIcons.connections, Routes.MORE_CONNECTIONS, emptySet()),
        MobileFeature(R.string.more_appearance, R.string.more_appearance_subtitle, DesktopIcons.appearance, Routes.MORE_APPEARANCE, emptySet()),
        MobileFeature(R.string.more_diagnostics, R.string.more_diagnostics_subtitle, DesktopIcons.diagnostics, Routes.MORE_DIAGNOSTICS, emptySet()),
    )
}
