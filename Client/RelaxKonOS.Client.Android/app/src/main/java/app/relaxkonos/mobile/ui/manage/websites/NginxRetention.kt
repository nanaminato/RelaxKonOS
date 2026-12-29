package app.relaxkonos.mobile.ui.manage.websites

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.SecureFlagPolicy
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.NginxRetentionWire
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.delay

@Composable
internal fun NginxRetentionPanel(session: RetentionSession, resumed: Boolean) {
    if (!session.allowed) return
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(session, lifecycle) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) session.dismiss()
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer); session.dismiss() }
    }
    var expanded by remember(session) { mutableStateOf(false) }
    TextButton(onClick = { expanded = !expanded; if (!expanded) session.dismiss() }) { Text(stringResource(R.string.ngx_ret_title)) }
    if (!expanded || !resumed) return
    Column {
        Text(stringResource(R.string.ngx_ret_help))
        OutlinedButton(onClick = session::load, enabled = !session.busy) { Text(stringResource(R.string.ngx_ret_list)) }
        session.rows.forEach { row ->
            TextButton(onClick = { session.select(row) }, enabled = !session.busy) { Text(row.id) }
        }
        OutlinedTextField(session.plan, session::changePlan, label = { Text(stringResource(R.string.ngx_ret_plan)) },
            enabled = !session.busy, singleLine = true)
        TextButton(onClick = session::checkReceipt, enabled = !session.busy && NginxRetentionWire.validPlan(session.plan)) {
            Text(stringResource(R.string.ngx_ret_check))
        }
        if (session.notice != 0 && session.grant == null && !session.busy) Text(stringResource(session.notice))
        session.receipt?.let { Text(stringResource(R.string.ngx_ret_done, it.id, it.revision)) }
    }
    val expires = session.review?.expiry ?: session.grant?.expiry
    LaunchedEffect(session, expires) {
        if (expires != null) {
            while (Instant.now() < expires) delay(250)
            session.dismiss()
        }
    }
    val secureDialog = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn)
    session.review?.let { review ->
        AlertDialog(properties = secureDialog, onDismissRequest = session::dismiss,
            title = { Text(stringResource(R.string.ngx_ret_issue)) },
            text = {
                val target = review.target
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(target.id)
                    Text(stringResource(R.string.ngx_ret_size, target.files, target.directories, target.bytes))
                    Text(target.revision)
                    target.recovery?.let {
                        Text(stringResource(if (it.committed) R.string.ngx_ret_cleanup else R.string.ngx_ret_recover))
                    }
                    Text(stringResource(R.string.ngx_ret_confirm, review.plan, review.receiptPlan))
                }
            },
            confirmButton = { TextButton(onClick = { session.authorize(review) }) { Text(stringResource(R.string.ngx_ret_issue)) } },
            dismissButton = { TextButton(onClick = session::dismiss) { Text(stringResource(R.string.common_cancel)) } })
    }
    session.grant?.let { grant ->
        var revealed by remember(grant) { mutableStateOf(false) }
        val time = grant.expiry.atZone(ZoneId.systemDefault()).format(DateTimeFormatter.ofPattern("HH:mm:ss"))
        AlertDialog(properties = secureDialog, onDismissRequest = session::dismiss,
            title = { Text(stringResource(R.string.ngx_ret_title)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(grant.review.target.id)
                    Text(grant.review.receiptPlan)
                    Text(stringResource(R.string.ngx_ret_use, time))
                    Text("-NginxRetentionAuthorization", fontFamily = FontFamily.Monospace)
                    TextButton(onClick = { revealed = !revealed }) {
                        Text(stringResource(if (revealed) R.string.certificates_uninstall_hide else R.string.certificates_uninstall_reveal))
                    }
                    if (revealed) Text(grant.code, Modifier.clearAndSetSemantics { }, fontFamily = FontFamily.Monospace)
                }
            },
            confirmButton = { TextButton(onClick = session::dismiss) { Text(stringResource(R.string.certificates_uninstall_revoke)) } })
    }
}
