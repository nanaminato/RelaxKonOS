package app.relaxkonos.mobile.ui.manage.smb

import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import kotlinx.coroutines.launch

@Composable internal fun SmbCreationEditor(model: SmbViewModel, owner: SessionState.Active, facts: SmbFacts,
    draft: SmbDraft, ready: Boolean, change: (SmbDraft) -> Unit, dismiss: () -> Unit, current: () -> Boolean) {
    val version = model.interactionVersion
    val scope = rememberCoroutineScope()
    var active by remember { mutableStateOf(true) }
    DisposableEffect(Unit) { onDispose { active = false } }
    var loading by remember { mutableStateOf(false) }
    var blocked by remember(draft) { mutableStateOf(false) }
    var review by remember(draft) { mutableStateOf<SmbCreationReview?>(null) }
    fun valid() = active && current() && model.state.facts === facts
    SmbShareEditor(draft, facts, ready && !loading, change, {
        if (valid() && !loading && !model.state.busy && draft.request().validCreation) {
            loading = true
            blocked = false
            scope.launch {
                try {
                    val result = model.previewCreation(owner, facts, draft.request())
                    if (valid()) {
                        review = result?.takeIf { it.applicable() }
                        blocked = review == null
                    }
                } finally { loading = false }
            }
        }
    }, dismiss, version)
    if (loading) LinearProgressIndicator()
    if (blocked) Text(stringResource(R.string.smb_patch_blocked))
    review?.let { confirmed ->
        val pending = remember(confirmed) { SmbConfirmation(facts, SmbChange(SmbChangeKind.CreateShare), confirmed.intent.draft) }
        SmbConfirmationDialog(pending, model.state.busy, ready && confirmed.applicable(),
            { if (review === confirmed) review = null }) {
            if (valid() && review === confirmed && draft.request() == confirmed.intent.draft) {
                review = null
                model.submitPatch(version, owner, facts, confirmed) { valid() && draft.request() == confirmed.intent.draft }
            }
        }
    }
}
