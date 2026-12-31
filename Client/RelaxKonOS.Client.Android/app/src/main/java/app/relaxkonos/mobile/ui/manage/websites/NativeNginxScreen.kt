package app.relaxkonos.mobile.ui.manage.websites

import androidx.compose.material3.*
import app.relaxkonos.mobile.data.NativeNginxRepository
import app.relaxkonos.mobile.data.ElevationAnswerProvider
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import androidx.compose.runtime.*
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.WebServerRepository
import app.relaxkonos.mobile.ui.common.SectionCard

@Composable
internal fun NativeNginxScreen(owner: SessionState.Active, repository: WebServerRepository,
    changes: NativeNginxRepository, answers: ElevationAnswerProvider) {
    var refresh by remember { mutableIntStateOf(0) }
    val scope = rememberCoroutineScope()
    var pending by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(owner.privilegedOperations) }
    var message by remember { mutableIntStateOf(0) }
    var review by remember { mutableStateOf<NginxFieldReview?>(null) }
    var locked by remember { mutableStateOf(false) }
    suspend fun observePending() {
        try { pending = changes.pending(owner); locked = false }
        catch (e: CancellationException) { throw e }
        catch (_: Exception) { locked = true; message = R.string.nginx_native_uncertain }
    }
    LaunchedEffect(owner) {
        if (owner.privilegedOperations) {
            observePending()
            busy = false
        }
    }
    fun perform(action: suspend () -> Unit) {
        if (busy) return
        busy = true
        message = 0
        scope.launch {
            try { action() }
            catch (e: CancellationException) { throw e }
            catch (_: Exception) { message = R.string.nginx_native_failed }
            finally {
                observePending()
                busy = false
            }
        }
    }
    fun complete(result: ApiResult<NginxFieldReceipt>) {
        val receipt = (result as? ApiResult.Success)?.value
        message = when (receipt?.outcome) {
            "verified" -> R.string.nginx_native_verified
            "diskVerified" -> R.string.nginx_native_disk
            "reconciledCandidate" -> R.string.nginx_native_reconciled_candidate
            "reconciledOriginal" -> R.string.nginx_native_reconciled_original
            "restored" -> R.string.nginx_native_restored
            "recoveryRequired", "unconfirmed", "inProgress", null -> R.string.nginx_native_uncertain
            else -> R.string.nginx_native_failed
        }
        refresh++
    }
    review?.let { plan ->
        AlertDialog(onDismissRequest = { review = null },
            title = { Text(stringResource(R.string.nginx_native_confirm)) },
            text = { Text(stringResource(if (plan.reload) R.string.nginx_native_review_reload else R.string.nginx_native_review_disk,
                fieldValue(plan.intent.target.kind, plan.intent.target.before) + (plan.intent.portEdit?.let { " · " + it.target.before } ?: ""),
                fieldValue(plan.intent.target.kind, plan.intent.after) + (plan.intent.portEdit?.let { " · " + it.after } ?: ""),
                plan.first, plan.last, plan.expires.toString())) },
            dismissButton = { TextButton(onClick = { review = null }) { Text(stringResource(R.string.common_cancel)) } },
            confirmButton = {
                Button(onClick = {
                    review = null
                    perform { complete(changes.confirm(owner, plan, answers)) }
                }) { Text(stringResource(R.string.nginx_native_confirm)) }
            })
    }
    SectionCard(stringResource(R.string.nginx_native_title)) {
        Text(stringResource(R.string.nginx_native_note), style = MaterialTheme.typography.bodySmall)
        if (message != 0 && pending == null && !locked) Text(stringResource(message))
        if (pending != null || locked) {
            Text(stringResource(R.string.nginx_native_uncertain))
            TextButton(enabled = !busy, onClick = {
                perform { if (pending != null) complete(changes.query(owner)) else observePending() }
            }) { Text(stringResource(R.string.nginx_native_query)) }
        }
        if (busy) LinearProgressIndicator()
        TextButton(enabled = !busy, onClick = { refresh++ }) { Text(stringResource(R.string.common_refresh)) }
        key(refresh) {
            var result by remember { mutableStateOf<ApiResult<NginxObservation<NginxInstance>>?>(null) }
            LaunchedEffect(Unit) { result = repository.nativeNginx(owner) }
            NativeResult(result, R.string.nginx_native_none) { instances ->
                var selected by remember { mutableStateOf(instances.first().ref) }
                instances.forEachIndexed { index, instance ->
                    val status = when (instance.processState) {
                        "running" -> R.string.nginx_native_running
                        "stopped" -> R.string.nginx_native_stopped
                        else -> R.string.nginx_native_unknown
                    }
                    FilterChip(selected == instance.ref, { selected = instance.ref }, enabled = !busy,
                        label = { Text("Nginx ${index + 1} · ${stringResource(status)}") })
                }
                key(selected) {
                    var sites by remember { mutableStateOf<ApiResult<NginxObservation<NginxSite>>?>(null) }
                    LaunchedEffect(Unit) { sites = repository.nativeSites(owner, selected) }
                    NativeResult(sites, R.string.nginx_native_empty) { rows ->
                        val hidden = stringResource(R.string.nginx_native_hidden)
                        for (row in rows) {
                            HorizontalDivider()
                            Text(row.names.joinToString { it ?: hidden }.ifEmpty { stringResource(R.string.nginx_native_unnamed) },
                                style = MaterialTheme.typography.titleSmall)
                            Text(row.listeners.joinToString { it ?: hidden }.ifEmpty { stringResource(R.string.nginx_native_implicit) })
                            if (row.explicitTls) Text(stringResource(R.string.nginx_native_tls))
                            if (owner.privilegedOperations && !locked && pending == null) for (target in row.targets) {
                                val switch = target.kind == NginxField.Certificate
                                var value by remember(target) { mutableStateOf(
                                    if (!switch) "" else if (target.before == "primary") "alternate" else "primary"
                                ) }
                                if (switch) {
                                    Text("${fieldValue(target.kind, target.before)} → ${fieldValue(target.kind, value)}")
                                } else {
                                    OutlinedTextField(value, { value = it.trim() }, singleLine = true, enabled = !busy,
                                        label = { Text(stringResource(if (target.kind == NginxField.ServerName)
                                            R.string.nginx_native_name else R.string.nginx_native_port)) })
                                }
                                val listener = if (target.kind == NginxField.ServerName && row.allowNamePort)
                                    row.targets.single { it.kind == NginxField.ListenPort } else null
                                var joint by remember(target, listener) { mutableStateOf(false) }
                                var port by remember(target, listener) { mutableStateOf("") }
                                if (listener != null) {
                                    FilterChip(joint, { joint = !joint }, enabled = !busy,
                                        label = { Text(stringResource(R.string.nginx_native_name_port)) })
                                    if (joint) OutlinedTextField(port, { port = it.trim() }, singleLine = true, enabled = !busy,
                                        label = { Text(stringResource(R.string.nginx_native_port)) })
                                }
                                Button(enabled = !busy && target.valid(value) && (!joint || listener?.valid(port) == true), onClick = {
                                    val intent = NginxFieldIntent(selected, target, value,
                                        if (joint) NginxPortEdit(requireNotNull(listener), port) else null)
                                    perform {
                                        review = (changes.preview(owner, intent) as? ApiResult.Success)?.value
                                        if (review == null) message = R.string.nginx_native_failed
                                    }
                                }) { Text(stringResource(if (switch) R.string.nginx_native_certificate_review else R.string.nginx_native_review)) }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun fieldValue(kind: NginxField, value: String): String =
    if (kind != NginxField.Certificate) value
    else stringResource(if (value == "primary") R.string.nginx_native_primary else R.string.nginx_native_alternate)

@Composable
private fun <T> NativeResult(result: ApiResult<NginxObservation<T>>?, empty: Int, content: @Composable (List<T>) -> Unit) {
    when (result) {
        null -> Text(stringResource(R.string.common_loading))
        is ApiResult.Success -> {
            when (result.value.coverage) {
                "complete" -> if (result.value.rows.isEmpty()) Text(stringResource(empty))
                "partial" -> Text(stringResource(R.string.nginx_native_partial))
                "unsupported" -> Text(stringResource(R.string.nginx_native_unsupported))
                else -> Text(stringResource(R.string.nginx_native_unavailable))
            }
            if (result.value.rows.isNotEmpty()) content(result.value.rows)
        }
        else -> Text(stringResource(R.string.nginx_native_unavailable))
    }
}
