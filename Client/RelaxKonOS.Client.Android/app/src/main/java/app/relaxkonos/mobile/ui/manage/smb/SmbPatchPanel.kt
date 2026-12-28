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

@Composable internal fun SmbPatchPanel(model: SmbViewModel, owner: SessionState.Active, facts: SmbFacts,
    share: SmbShare, ready: Boolean, current: () -> Boolean) {
    val scope = rememberCoroutineScope()
    val version = model.interactionVersion
    var description by remember { mutableStateOf(share.description.orEmpty()) }
    val original = share.diskFlags?.readOnly
    var readOnly by remember { mutableStateOf(original) }
    var review by remember { mutableStateOf<SmbPatchReview?>(null) }
    var loading by remember { mutableStateOf(false) }
    var failed by remember { mutableStateOf(false) }
    var confirming by remember { mutableStateOf(false) }
    var active by remember { mutableStateOf(true) }
    DisposableEffect(Unit) { onDispose { active = false } }
    val patch = runCatching { SmbPatch(share, description.takeIf { it != share.description.orEmpty() },
        readOnly.takeIf { it != original }) }.getOrNull()
    val enabled = ready && !loading
    Text(stringResource(R.string.smb_patch_title), style = MaterialTheme.typography.titleMedium)
    OutlinedTextField(description, { if (it.length <= 255) { description = it; review = null; failed = false } },
        enabled = enabled, singleLine = true, label = { Text(stringResource(R.string.smb_description)) },
        modifier = Modifier.fillMaxWidth())
    if (share.providerId == "samba.disk" && original != null) {
        SmbCheck(readOnly == true, enabled, R.string.smb_read_only) { readOnly = it; review = null; failed = false }
    }
    if (description != share.description.orEmpty() && readOnly != original)
        Text(stringResource(R.string.smb_patch_separate), style = MaterialTheme.typography.bodySmall)
    val removal = if (facts.canReviewRemoval(share) && description == share.description.orEmpty() && readOnly == original)
        SmbPatch(share, null, null, removeDefinition = true) else null
    fun preview(change: SmbPatch?) {
        if (!loading && current() && change != null) {
            loading = true
            failed = false
            review = null
            scope.launch {
                try {
                    val result = model.previewPatch(owner, facts, change)
                    if (active && current()) { review = result; failed = result == null }
                } finally { loading = false }
            }
        }
    }
    OutlinedButton(enabled = enabled && patch != null, onClick = { preview(patch) }) {
        Text(stringResource(R.string.smb_patch_preview))
    }
    if (facts.canReviewRemoval(share)) {
        OutlinedButton(enabled = enabled && removal != null, onClick = { preview(removal) }) {
            Text(stringResource(R.string.smb_preview_removal))
        }
    }
    if (loading) LinearProgressIndicator(Modifier.fillMaxWidth())
    if (failed) Text(stringResource(R.string.smb_patch_failed))
    val reviewed = review ?: return
    if (reviewed.patch != patch && reviewed.patch != removal) return
    PatchSummary(reviewed)
    if (!reviewed.applicable() || !facts.covers(reviewed)) {
        Text(stringResource(R.string.smb_patch_blocked))
        if (reviewed.blockers.isNotEmpty()) Text(reviewed.blockers.joinToString(), style = MaterialTheme.typography.bodySmall)
        return
    }
    Button(enabled = enabled, onClick = { if (current() && review === reviewed) confirming = true }) {
        Text(stringResource(R.string.smb_patch_apply))
    }
    if (confirming) AlertDialog(onDismissRequest = { confirming = false },
        title = { Text(stringResource(R.string.smb_confirm)) },
        text = { Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            Text(share.name); Text(share.path); PatchSummary(reviewed)
        } },
        confirmButton = { Button(enabled = enabled, onClick = {
            if (confirming && current() && review === reviewed) {
                confirming = false
                model.submitPatch(version, owner, facts, reviewed) { active && current() && review === reviewed }
            }
        }) { Text(stringResource(R.string.smb_patch_apply)) } },
        dismissButton = { TextButton(onClick = { confirming = false }) { Text(stringResource(R.string.common_cancel)) } })
}

@Composable private fun PatchSummary(review: SmbPatchReview) {
    val patch = review.patch
    if (patch.removeDefinition) {
        Text(stringResource(R.string.smb_remove_definition) + " · " + patch.target.name)
        Text(stringResource(R.string.smb_remove_connections))
    }
    patch.description?.let { Text(stringResource(R.string.smb_description) + " · " +
        (patch.target.description?.ifEmpty { "—" } ?: "—") + " → " + it.ifEmpty { "—" }) }
    patch.readOnly?.let {
        Text(stringResource(R.string.smb_read_only) + " · " + smbFlag(!it) + " → " + smbFlag(it))
        Text(stringResource(R.string.smb_patch_access))
    }
    Text(stringResource(R.string.smb_patch_reload) + " · " + smbFlag(review.reload))
    Text(stringResource(R.string.smb_patch_impact))
}
