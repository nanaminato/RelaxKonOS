package app.relaxkonos.mobile.ui.manage.smb

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.launch

@Composable internal fun PermissionReviewPanel(model: SmbViewModel, owner: SessionState.Active, facts: SmbFacts,
    share: SmbShare, draft: SmbDraft, ready: Boolean, current: () -> Boolean) {
    var details by remember { mutableStateOf<SmbPermissionDetails?>(null) }
    var reading by remember { mutableStateOf(true) }
    LaunchedEffect(Unit) {
        try { details = model.permissions(owner, facts, share) }
        finally { reading = false }
    }
    if (reading) { LinearProgressIndicator(Modifier.fillMaxWidth()); return }
    val acl = details
    if (acl?.permissionRevision == null || acl.directoryAcl == null || acl.shareAcl != SmbAcl("present", false, false)) {
        Text(stringResource(R.string.smb_acl_unverified))
        return
    }
    val intent = runCatching { SmbPermissionIntent.from(share, acl, draft.permissions) }.getOrNull()
    if (intent == null) {
        Text(stringResource(R.string.smb_permission_delta_invalid))
        return
    }
    key(draft) {
        val scope = rememberCoroutineScope()
        val version = model.interactionVersion
        var active by remember { mutableStateOf(true) }
        DisposableEffect(Unit) { onDispose { active = false } }
        var loading by remember { mutableStateOf(false) }
        var failed by remember { mutableStateOf(false) }
        var review by remember { mutableStateOf<SmbPermissionReview?>(null) }
        OutlinedButton(enabled = ready && !loading, onClick = {
            if (current() && !loading) {
                loading = true
                failed = false
                scope.launch {
                    try {
                        val response = model.previewPermissions(owner, facts, intent)
                        if (active && current()) {
                            review = response?.takeIf { it.applicable() }
                            failed = review == null
                        }
                    } finally { loading = false }
                }
            }
        }) { Text(stringResource(R.string.smb_patch_preview)) }
        if (loading) LinearProgressIndicator(Modifier.fillMaxWidth())
        if (failed) Text(stringResource(R.string.smb_patch_blocked))
        review?.let { confirmed ->
            AlertDialog(onDismissRequest = { review = null },
                title = { Text(stringResource(R.string.smb_permissions)) },
                text = { Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    Text(share.name)
                    Text(share.path)
                    Text(stringResource(R.string.smb_patch_access))
                    confirmed.intent.changes.forEach { delta ->
                        val before = delta.before?.let { smbAccessLabel(it) } ?: "—"
                        val after = delta.after?.let { smbAccessLabel(it) } ?: "—"
                        Text(delta.sid + " · " + before + " → " + after)
                    }
                } },
                confirmButton = { Button(enabled = ready, onClick = {
                    if (active && current() && review === confirmed) {
                        review = null
                        model.submitPatch(version, owner, facts, confirmed) { active && current() }
                    }
                }) { Text(stringResource(R.string.smb_patch_apply)) } },
                dismissButton = { TextButton(onClick = { review = null }) { Text(stringResource(R.string.common_cancel)) } })
        }
    }
}
