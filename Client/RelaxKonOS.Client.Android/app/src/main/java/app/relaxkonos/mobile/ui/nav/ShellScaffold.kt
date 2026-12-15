package app.relaxkonos.mobile.ui.nav

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.NavigationRail
import androidx.compose.material3.NavigationRailItem
import androidx.compose.material3.NavigationRailItemDefaults
import androidx.compose.material3.NavigationDrawerItem
import androidx.compose.material3.NavigationDrawerItemDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Scaffold
import androidx.compose.material3.ScaffoldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.LayoutDirection
import app.relaxkonos.mobile.AppContainer
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.security.model.SavedLogin
import app.relaxkonos.mobile.core.layout.LayoutState
import app.relaxkonos.mobile.core.layout.layoutStateFor
import app.relaxkonos.mobile.ui.icons.DesktopIcon
import app.relaxkonos.mobile.ui.icons.DesktopIcons
import app.relaxkonos.mobile.ui.more.LocalSettingsNavigationGuard
import app.relaxkonos.mobile.ui.more.SettingsNavigationGuard
import app.relaxkonos.mobile.ui.terminal.LocalTerminalImmersive
import app.relaxkonos.mobile.ui.theme.Spacing

/**
 * The authenticated shell.
 *
 * Compact uses a bottom bar; larger windows use a rail and wide windows a labelled drawer
 * without reducing the content below its own layout breakpoint (`Shell.Design.md` §3.2). The destination list is derived
 * from the server's advertised capabilities, so an entry that the server cannot serve is absent rather
 * than disabled.
 *
 * The shell paints nothing itself — its scaffolds are transparent so the window backdrop from
 * `MainActivity` shows through, which is what lets the sign-in screen and the shell share one
 * background. The navigation surfaces are opaque on purpose: a bar the user drags over must not make
 * the content behind it legible.
 */
@Composable
fun ShellScaffold(
    container: AppContainer,
    navigator: MobileNavigator,
    session: SessionState.Active,
    onSignOut: () -> Unit,
    onSwitchLogin: (SavedLogin?) -> Unit,
) {
    ShellNavigation(session, navigator) { layout, modifier ->
        MobileNavHost(container = container, navigator = navigator, session = session,
            layoutState = layout, onSignOut = onSignOut, onSwitchLogin = onSwitchLogin, modifier = modifier)
    }
}

@Composable
internal fun ShellNavigation(
    session: SessionState.Active,
    navigator: MobileNavigator,
    host: @Composable (LayoutState, Modifier) -> Unit,
) {
    val guard = remember(session.sessionInstanceId, navigator) { SettingsNavigationGuard() }
    // A terminal page may ask the shell to hide the bottom bar while the user reads. The page owns
    // the preference; the shell still owns whether a navigation surface exists at all.
    val terminalImmersive = remember(session) { mutableStateOf(false) }
    CompositionLocalProvider(LocalTerminalImmersive provides terminalImmersive, LocalSettingsNavigationGuard provides guard) {
    BoxWithConstraints(modifier = Modifier.fillMaxSize()) {
        val layoutState = layoutStateFor(maxWidth)
        val terminalKeyboardOpen = navigator.route == Routes.TERMINAL && WindowInsets.ime.getBottom(LocalDensity.current) > 0
        val destinations = remember(session.capabilities) { TopDestination.visible(session.capabilities) }

        // The system back key unwinds the active destination's own stack first, and only then leaves
        // the destination (design §4.1).
        BackHandler(enabled = !navigator.isAtDestinationRoot) { navigator.pop() }

        fun select(destination: TopDestination) = guard.leaveWorkspace {
            if (navigator.currentDestination == destination.route) {
                navigator.popToDestinationRoot()
            } else {
                navigator.select(destination.route)
            }
        }

        val compact = layoutState == LayoutState.Compact
        val drawer = maxWidth >= 1200.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
        // Keep the destination in the same composition as navigation moves around it.
        Scaffold(
            containerColor = Color.Transparent,
            contentWindowInsets = if (compact) ScaffoldDefaults.contentWindowInsets else WindowInsets(0),
            bottomBar = {
                if (compact && !terminalKeyboardOpen && !terminalImmersive.value) Column {
                    HorizontalDivider(
                        thickness = 1.dp,
                        color = MaterialTheme.colorScheme.outlineVariant,
                    )
                    NavigationBar(
                        containerColor = MaterialTheme.colorScheme.surface,
                        tonalElevation = 0.dp,
                    ) {
                        destinations.forEach { destination ->
                            NavigationBarItem(
                                colors = NavigationBarItemDefaults.colors(
                                    indicatorColor = MaterialTheme.colorScheme.primaryContainer,
                                    selectedTextColor = MaterialTheme.colorScheme.primary,
                                ),
                                selected = navigator.currentDestination == destination.route,
                                onClick = { select(destination) },
                                icon = {
                                    // Drawn with `Image`, not `Icon`: the desktop artwork is
                                    // full colour, and a Material tint would flatten it.
                                    DesktopIcon(icon = destination.iconRes, size = 26.dp)
                                },
                                label = { Text(stringResource(destination.labelRes)) },
                            )
                        }
                    }
                }
            },
        ) { padding ->
            val area = if (compact) Modifier.padding(padding).consumeWindowInsets(padding)
                else Modifier.safeDrawingPadding()
            Row(Modifier.fillMaxSize().then(area)) {
                if (drawer) {
                    Surface(
                        modifier = Modifier.width(200.dp).fillMaxHeight(),
                        color = MaterialTheme.colorScheme.surfaceContainerLow,
                    ) {
                        Column(
                            Modifier.verticalScroll(rememberScrollState()).padding(Spacing.md),
                        ) {
                            RailHeader()
                            destinations.forEach { destination ->
                                val selected = navigator.currentDestination == destination.route
                                val accent = MaterialTheme.colorScheme.primary
                                NavigationDrawerItem(
                                    selected = selected,
                                    colors = NavigationDrawerItemDefaults.colors(
                                        selectedContainerColor = MaterialTheme.colorScheme.primaryContainer,
                                        selectedTextColor = MaterialTheme.colorScheme.onPrimaryContainer,
                                    ),
                                    onClick = { select(destination) },
                                    icon = { DesktopIcon(icon = destination.iconRes, size = 26.dp) },
                                    label = { Text(stringResource(destination.labelRes)) },
                                    shape = MaterialTheme.shapes.medium,
                                    modifier = Modifier.padding(vertical = Spacing.xs).drawWithContent {
                                        drawContent()
                                        if (selected) {
                                            val width = 3.dp.toPx()
                                            val height = 18.dp.toPx()
                                            val x = if (layoutDirection == LayoutDirection.Ltr) 0f else size.width - width
                                            drawRoundRect(accent, Offset(x, (size.height - height) / 2),
                                                Size(width, height), CornerRadius(width / 2))
                                        }
                                    },
                                )
                            }
                        }
                    }
                } else if (!compact) {
                    NavigationRail(
                        modifier = Modifier.fillMaxHeight().verticalScroll(rememberScrollState()),
                        containerColor = MaterialTheme.colorScheme.surface,
                        // The surrounding Row already applied the window insets.
                        windowInsets = WindowInsets(0),
                        header = { RailHeader() },
                    ) {
                        destinations.forEach { destination ->
                            NavigationRailItem(
                                colors = NavigationRailItemDefaults.colors(
                                    indicatorColor = MaterialTheme.colorScheme.primaryContainer,
                                    selectedTextColor = MaterialTheme.colorScheme.primary,
                                ),
                                selected = navigator.currentDestination == destination.route,
                                onClick = { select(destination) },
                                icon = { DesktopIcon(icon = destination.iconRes, size = 26.dp) },
                                label = {
                                    Text(stringResource(destination.labelRes))
                                },
                            )
                        }
                    }
                }
                val margin = when {
                    compact -> 0.dp
                    drawer -> Spacing.sm
                    else -> Spacing.xs
                }
                WorkspaceContent(Modifier.weight(1f).fillMaxHeight().padding(horizontal = margin), host)
            }
        }
    }
    }
}

// The rail width depends on its labels. Classify the space left after navigation and insets.
@Composable
private fun WorkspaceContent(modifier: Modifier, host: @Composable (LayoutState, Modifier) -> Unit) {
    BoxWithConstraints(modifier) {
        host(layoutStateFor(maxWidth), Modifier.fillMaxSize())
    }
}

/** Anchors the rail: without a mark at the top it reads as a row of loose icons. */
@Composable
private fun RailHeader() {
    DesktopIcon(
        icon = DesktopIcons.brand,
        size = 36.dp,
        modifier = Modifier.padding(bottom = Spacing.md),
    )
}
