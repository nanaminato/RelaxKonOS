package app.relaxkonos.mobile.ui.common

import android.content.Context
import android.text.format.Formatter
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.FileElevationCapabilities
import app.relaxkonos.mobile.data.ReminderKind
import app.relaxkonos.mobile.security.UnlockFailure
import java.text.DateFormat
import java.util.Date

/** Mirrors `HostElevationCapability.NativeServiceAction`; a host capability, not a file capability. */
const val CAPABILITY_NATIVE_SERVICE_ACTION = "nativeServiceAction"

/**
 * Localised name of an elevation capability.
 *
 * `Shell.Design.md` §3.4 requires the elevation dialog to name the capability being
 * authorized, while §8 forbids putting the raw enum name on screen. Those two rules together mean the
 * capability must be translated here rather than interpolated.
 */
@Composable
fun capabilityLabel(capability: String): String = stringResource(
    when (capability) {
        FileElevationCapabilities.READ -> R.string.capability_read
        FileElevationCapabilities.WRITE -> R.string.capability_write
        FileElevationCapabilities.CREATE_DIRECTORY -> R.string.capability_create_directory
        FileElevationCapabilities.DELETE -> R.string.capability_delete
        FileElevationCapabilities.RENAME -> R.string.capability_rename
        FileElevationCapabilities.MOVE -> R.string.capability_move
        FileElevationCapabilities.COPY -> R.string.capability_copy
        FileElevationCapabilities.UPLOAD -> R.string.capability_upload
        CAPABILITY_NATIVE_SERVICE_ACTION -> R.string.capability_native_service_action
        "criticalAlertSuppress" -> R.string.event_center_suppression_grant
        "hostNetworkChange" -> R.string.tailscale_network_authorization
        else -> R.string.capability_unknown
    },
)

/** Localised text for an unlock failure. The raw platform error is never shown. */
@Composable
fun unlockFailureLabel(failure: UnlockFailure): String = stringResource(unlockFailureRes(failure))

/**
 * The same text from a non-composable context — a coroutine reporting a failed biometric step, for
 * instance. Both entry points share one mapping so the two can never disagree.
 */
fun unlockFailureLabel(context: Context, failure: UnlockFailure): String =
    context.getString(unlockFailureRes(failure))

/** The same failure as a message a screen can hold in its own state. */
fun unlockFailureMessage(failure: UnlockFailure): UiMessage = UiMessage(unlockFailureRes(failure))

private fun unlockFailureRes(failure: UnlockFailure): Int = when (failure) {
    UnlockFailure.LockedOut -> R.string.vault_failure_locked_out
    UnlockFailure.LockedOutPermanently -> R.string.vault_failure_locked_out_permanent
    UnlockFailure.KeyInvalidated -> R.string.vault_failure_key_invalidated
    UnlockFailure.Unavailable -> R.string.vault_failure_unavailable
    UnlockFailure.Tampered -> R.string.vault_failure_tampered
    UnlockFailure.Unknown -> R.string.vault_failure_unknown
}

/**
 * Localised name of a reminder the user has silenced, listed on the account-and-security page.
 *
 * The mapping is exhaustive on purpose: a new [ReminderKind] cannot reach the settings page without a
 * sentence of its own, and neither the enum name nor its storage key is ever rendered
 * (`Shell.Design.md` §8).
 */
@Composable
fun reminderLabel(kind: ReminderKind): String = stringResource(reminderLabelRes(kind))

fun reminderLabelRes(kind: ReminderKind): Int = when (kind) {
    ReminderKind.LoginCredentialNotSavedDevice -> R.string.reminder_login_credential_not_saved_device
    ReminderKind.SavedPasswordUnavailable -> R.string.reminder_saved_password_unavailable
    ReminderKind.ServerCenterCredentialNotSaved -> R.string.reminder_server_center_credential_not_saved
}

/** Platform-localised file size, or `null` when the server did not report one. */
@Composable
fun formatSize(bytes: Long?): String? {
    val context = LocalContext.current
    return bytes?.let { Formatter.formatFileSize(context, it) }
}

/** Localised, compact uptime with the two most meaningful elapsed units. */
@Composable
fun formatUptime(seconds: Long): String {
    val totalSeconds = seconds.coerceAtLeast(0)
    val days = totalSeconds / 86_400
    val hours = (totalSeconds % 86_400) / 3_600
    val minutes = (totalSeconds % 3_600) / 60
    val remainingSeconds = totalSeconds % 60
    return when {
        days > 0 -> stringResource(R.string.home_value_uptime_days_hours, days, hours)
        hours > 0 -> stringResource(R.string.home_value_uptime_hours_minutes, hours, minutes)
        minutes > 0 -> stringResource(R.string.home_value_uptime_minutes_seconds, minutes, remainingSeconds)
        else -> stringResource(R.string.home_value_uptime_seconds, remainingSeconds)
    }
}

/** Platform-localised date and time, or `null` when the server did not report one. */
fun formatTimestamp(epochMillis: Long?): String? =
    epochMillis?.let { DateFormat.getDateTimeInstance(DateFormat.MEDIUM, DateFormat.SHORT).format(Date(it)) }
