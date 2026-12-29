package app.relaxkonos.mobile.ui.manage.proxy

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.SecureFlagPolicy
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.core.auth.SessionState
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.Checkbox
import androidx.compose.material3.HorizontalDivider
import androidx.compose.ui.semantics.Role
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

internal fun proxyChoices(profiles: List<ProxyProfile>, subscriptions: List<ProxySubscription>,
    orphans: List<SubscriptionTarget>): List<ProxyUninstallTarget> {
    val byId = profiles.associateBy { it.id }
    val linked = subscriptions.mapTo(mutableSetOf()) { it.profileId }
    val seen = subscriptions.mapTo(mutableSetOf()) { it.id }
    require(byId.size == profiles.size && seen.size == subscriptions.size)
    return buildList {
        subscriptions.forEach { row ->
            val profile = requireNotNull(byId[row.profileId])
            if (!row.active && !profile.active)
                add(ProxyUninstallTarget.Subscription(SubscriptionTarget(row.id, row.profileId, false), row.name))
        }
        orphans.forEach {
            require(it.missing && it.profileId !in byId && seen.add(it.id))
            add(ProxyUninstallTarget.Subscription(it, null))
        }
        profiles.filter { !it.active && it.engineId == "mihomo" && it.id !in linked }
            .forEach { add(ProxyUninstallTarget.Profile(it)) }
    }
}

internal enum class ProxyHandoffResult { Cancelled, Blocked, Revoked, Unknown }

internal class ProxyUninstall(val owner: SessionState.Active) {
    private val submitted = CompletableDeferred<List<ProxyUninstallTarget>>()
    private val confirmed = CompletableDeferred<Boolean>()
    private val closed = CompletableDeferred<Unit>()
    var choices by mutableStateOf<List<ProxyUninstallTarget>?>(null)
        private set
    var selected by mutableStateOf(emptyList<ProxyUninstallTarget>())
        private set
    var reviews by mutableStateOf<List<ProxyUninstallReview>?>(null)
        private set
    var grants by mutableStateOf<List<ProxyUninstallGrant>?>(null)
        private set

    fun toggle(target: ProxyUninstallTarget) {
        if (choices?.contains(target) != true) return
        if (target in selected) selected -= target
        else if (selected.size < 16) selected += target
    }

    fun submit(snapshot: List<ProxyUninstallTarget>) {
        if (choices != null && selected === snapshot && snapshot.size in 1..16) {
            choices = null
            submitted.complete(snapshot)
        }
    }

    fun confirm(snapshot: List<ProxyUninstallReview>) {
        if (reviews === snapshot && snapshot.all { it.expires > System.currentTimeMillis() }) {
            reviews = null
            confirmed.complete(true)
        }
    }

    fun close() {
        choices = null
        reviews = null
        grants = null
        closed.complete(Unit)
        submitted.complete(emptyList())
        confirmed.complete(false)
    }

    suspend fun run(rows: List<ProxyUninstallTarget>, valid: () -> Boolean,
        review: suspend (ProxyUninstallTarget) -> ApiResult<ProxyUninstallReview>,
        issue: suspend (ProxyUninstallReview) -> ApiResult<ProxyUninstallGrant>,
        revoke: suspend (ProxyUninstallGrant) -> ApiResult<Unit>): ProxyHandoffResult {
        fun current() = !closed.isCompleted && valid()
        if (!current()) return ProxyHandoffResult.Cancelled
        choices = rows
        val targets = submitted.await()
        if (targets.isEmpty()) return ProxyHandoffResult.Cancelled
        val plans = targets.map { target ->
            if (!current()) return ProxyHandoffResult.Cancelled
            (review(target) as? ApiResult.Success)?.value?.takeIf { it.target === target }
                ?: return ProxyHandoffResult.Blocked
        }
        if (!current()) return ProxyHandoffResult.Cancelled
        if (plans.distinctBy { it.planId }.size != plans.size) return ProxyHandoffResult.Blocked
        reviews = plans
        var deadline = plans.minOf { it.expires }
        val accepted = withTimeoutOrNull(deadline - System.currentTimeMillis()) { confirmed.await() }
        reviews = null
        if (accepted != true || !current()) return ProxyHandoffResult.Cancelled
        val issued = mutableListOf<ProxyUninstallGrant>()
        var uncertain = false
        try {
            for (plan in plans) {
                if (!current() || deadline <= System.currentTimeMillis()) break
                val grant = (issue(plan) as? ApiResult.Success)?.value
                if (grant != null) issued += grant
                if (grant?.review !== plan) {
                    uncertain = true
                    break
                }
                deadline = minOf(deadline, grant.expires)
            }
            if (current() && issued.size == plans.size && !uncertain && deadline > System.currentTimeMillis()) {
                grants = issued.toList()
                withTimeoutOrNull(deadline - System.currentTimeMillis()) { closed.await() }
            }
        } finally {
            close()
            withContext(NonCancellable) {
                for (grant in issued) {
                    val result = runCatching { withTimeoutOrNull(8000) { revoke(grant) } }.getOrNull()
                    if (result !is ApiResult.Success) uncertain = true
                }
            }
        }
        return when {
            uncertain -> ProxyHandoffResult.Unknown
            issued.isEmpty() -> ProxyHandoffResult.Cancelled
            else -> ProxyHandoffResult.Revoked
        }
    }
}

@Composable
private fun ProxyUninstallRow(target: ProxyUninstallTarget) {
    Column {
        when (target) {
            is ProxyUninstallTarget.Profile -> {
                Text(stringResource(R.string.mihomo_profiles) + " · " + target.row.name)
                Text(stringResource(R.string.mihomo_revision, target.row.revision))
            }
            is ProxyUninstallTarget.Subscription -> {
                Text(stringResource(R.string.mihomo_subscriptions) + " · " +
                    (target.name ?: stringResource(R.string.mihomo_handoff_missing)))
                Text(target.row.profileId)
            }
        }
        Text(target.id)
    }
}

@Composable
internal fun ProxyUninstallDialog(handoff: ProxyUninstall) {
    val choices = handoff.choices
    val selected = handoff.selected
    val reviews = handoff.reviews
    val grants = handoff.grants
    if (choices == null && reviews == null && grants == null) return
    var reveal by remember(grants) { mutableStateOf(false) }
    AlertDialog(
        properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
        onDismissRequest = handoff::close,
        title = { Text(stringResource(R.string.mihomo_handoff)) },
        text = {
            key(choices, reviews) {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    if (choices != null) {
                        Text(stringResource(if (choices.isEmpty()) R.string.mihomo_handoff_empty else R.string.mihomo_handoff_choose))
                        choices.forEach { row ->
                            val number = selected.indexOf(row) + 1
                            Row(Modifier.fillMaxWidth().toggleable(number > 0, enabled = number > 0 || selected.size < 16,
                                role = Role.Checkbox, onValueChange = { handoff.toggle(row) })) {
                                Checkbox(checked = number > 0, onCheckedChange = null)
                                if (number > 0) Text("$number. ")
                                ProxyUninstallRow(row)
                            }
                            HorizontalDivider()
                        }
                    } else {
                        val expires = grants?.minOf { it.expires } ?: requireNotNull(reviews).minOf { it.expires }
                        val time = Instant.ofEpochMilli(expires).atZone(ZoneId.systemDefault())
                            .format(DateTimeFormatter.ofPattern("HH:mm:ss"))
                        Text(stringResource(if (grants == null) R.string.mihomo_handoff_confirm else R.string.mihomo_handoff_help, time))
                        if (grants != null) {
                            Text("Linux  --proxy-authorizations", fontFamily = FontFamily.Monospace)
                            Text("Windows  -ProxyAuthorizations", fontFamily = FontFamily.Monospace)
                            TextButton(onClick = { reveal = !reveal }) {
                                Text(stringResource(if (reveal) R.string.mihomo_handoff_hide else R.string.mihomo_handoff_show))
                            }
                            if (reveal) Text(grants.joinToString(",") { it.code }, Modifier.clearAndSetSemantics { },
                                fontFamily = FontFamily.Monospace)
                        }
                        (reviews ?: requireNotNull(grants).map { it.review }).forEachIndexed { i, plan ->
                            HorizontalDivider()
                            Text((i + 1).toString() + ". " + plan.planId)
                            ProxyUninstallRow(plan.target)
                        }
                    }
                }
            }
        },
        confirmButton = {
            when {
                choices != null -> TextButton(enabled = selected.isNotEmpty(), onClick = { handoff.submit(selected) }) {
                    Text(stringResource(R.string.mihomo_handoff_review, selected.size))
                }
                reviews != null -> TextButton(onClick = { handoff.confirm(reviews) }) { Text(stringResource(R.string.mihomo_handoff_issue)) }
                else -> TextButton(onClick = handoff::close) { Text(stringResource(R.string.mihomo_handoff_close)) }
            }
        },
        dismissButton = {
            if (grants == null) TextButton(onClick = handoff::close) { Text(stringResource(R.string.common_cancel)) }
        }
    )
}
