package app.relaxkonos.mobile.ui.manage.websites

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.manage.certificates.*
import app.relaxkonos.mobile.ui.theme.Spacing
import app.relaxkonos.mobile.RelaxKonApplication
import androidx.compose.ui.platform.LocalContext
import app.relaxkonos.mobile.data.ExternalServiceAddresses

@Composable
internal fun WebSiteList(server: WebServer, state: NginxState, canManage: Boolean, model: NginxViewModel,
    onDelete: (WebServerSite) -> Unit, confirm: (Int, () -> Unit) -> Unit) {
    val container = (LocalContext.current.applicationContext as RelaxKonApplication).container
    val owner = container.activeSession
    Text(stringResource(R.string.websites_site_manager), style = MaterialTheme.typography.titleSmall)
    val observed = (state.sites[server.id] as? ApiResult.Success)?.value
    val verified = observed?.revision != null && observed.pendingOperationId == null
    if (verified && canManage && server.canRead && server.canTestConfiguration) OutlinedButton(enabled = !state.busy,
        onClick = { model.editSite(server) }) { Text(stringResource(R.string.websites_site_create)) }
    PageActionRow(refresh = {
        TextButton(enabled = !state.busy, onClick = { model.inspectSites(server.id) }) { ActionLabel(R.string.common_refresh) }
    })
    when (val sites = state.sites[server.id]) {
        is ApiResult.Success -> {
            val revision = sites.value.revision
            if (revision == null) Text(stringResource(R.string.nginx_publication_drift))
            sites.value.pendingOperationId?.let { id ->
                Text(stringResource(R.string.websites_site_interrupted, id))
                if (canManage && revision != null) OutlinedButton(enabled = !state.busy && !state.loading, onClick = {
                    confirm(R.string.websites_site_ack_confirm) { model.acknowledgePublication(server.id, id, revision) }
                }) { Text(stringResource(R.string.websites_site_ack)) }
            }
            if (sites.value.records.isEmpty()) Text(stringResource(R.string.websites_no_sites))
            sites.value.records.forEach { site ->
                Text(site.name, style = MaterialTheme.typography.titleSmall)
                Text(site.bindings.joinToString(", ") { "${it.domain}:${it.port}" }, style = MaterialTheme.typography.bodySmall)
                Text(site.rootPath ?: stringResource(R.string.websites_site_proxy_only), style = MaterialTheme.typography.bodySmall)
                SiteCertificateBinding(site, state.certificates)
                ServiceAccess(ExternalServiceAddresses.site(site), ready = verified && !state.busy && !state.loading) {
                    owner != null && container.activeSession === owner &&
                        (model.state.sites[server.id] as? ApiResult.Success)?.value?.records?.any { it == site } == true
                }
                site.routes.forEach { Text("${it.path} → ${it.upstream}", style = MaterialTheme.typography.bodySmall) }
                if (verified && canManage && server.canTestConfiguration) Row(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    OutlinedButton(enabled = !state.busy && state.pendingSites.none { it.serverId == server.id && it.siteId == site.id },
                        onClick = { model.editSite(server, site) }) { Text(stringResource(R.string.websites_site_edit)) }
                    TextButton(enabled = !state.busy && state.pendingSites.none { it.serverId == server.id && it.siteId == site.id },
                        onClick = { onDelete(site) }) { ActionLabel(R.string.common_delete) }
                }
            }
        }
        else -> Text(stringResource(R.string.websites_sites_unavailable), color = MaterialTheme.colorScheme.error)
    }
}

@Composable
internal fun WebSiteRecovery(state: NginxState, model: NginxViewModel, confirm: (Int, () -> Unit) -> Unit) {
    state.pendingSites.forEach { pending ->
        Text(stringResource(R.string.websites_site_pending, pending.serverId, pending.siteId), style = MaterialTheme.typography.bodySmall)
        val facts = state.siteFacts[pending.serverId]
        val current = (facts as? ApiResult.Success)?.value?.records?.firstOrNull { it.id == pending.siteId }
        Text(stringResource(when {
            facts !is ApiResult.Success -> R.string.websites_site_facts_unknown
            current == null -> R.string.websites_site_facts_absent
            state.siteDraft?.takeIf { it.id == pending.siteId }?.request()?.matches(current) == true -> R.string.websites_site_facts_match
            else -> R.string.websites_site_facts_present
        }), style = MaterialTheme.typography.bodySmall)
        current?.let { Text("${it.name} · ${it.updatedAt}", style = MaterialTheme.typography.bodySmall) }
        TextButton(enabled = !state.busy, onClick = { model.inspectSites(pending.serverId) }) { Text(stringResource(R.string.websites_site_inspect)) }
        if (facts is ApiResult.Success && facts.value.revision != null && facts.value.pendingOperationId == null) TextButton(enabled = !state.busy, onClick = {
            confirm(R.string.websites_site_accept_confirm) { model.acceptSiteFacts(pending) }
        }) { Text(stringResource(R.string.websites_site_accept)) }
    }
}

private enum class SiteReview(val action: Int, val message: Int) {
    Apply(R.string.websites_site_apply, R.string.websites_site_apply_confirm),
    Reload(R.string.websites_site_reload, R.string.websites_site_reload_confirm),
    Discard(R.string.websites_site_discard, R.string.websites_site_discard_confirm)
}

@Composable
internal fun WebSiteEditor(state: NginxState, model: NginxViewModel) {
    val draft = state.siteDraft ?: return
    val pending = state.pendingSites.any { it.serverId == draft.serverId && it.siteId == draft.id }
    val locked = state.busy || pending
    val changed = draft != state.initialSiteDraft
    var review by remember(draft, pending) { mutableStateOf<SiteReview?>(null) }
    fun close() {
        if (state.busy) return
        if (changed) review = SiteReview.Discard else model.closeSiteDraft()
    }
    AlertDialog(onDismissRequest = ::close, modifier = Modifier.imePadding(),
        title = { Text(stringResource(if (draft.expectedUpdatedAt == null) R.string.websites_site_create else R.string.websites_site_edit)) },
        text = { Column(Modifier.heightIn(max = 430.dp).verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
            Text(stringResource(R.string.websites_site_editor_note), style = MaterialTheme.typography.bodySmall)
            OutlinedTextField(draft.name, { model.updateSiteDraft(draft.copy(name = it)) }, enabled = !locked, singleLine = true,
                modifier = Modifier.fillMaxWidth(), label = { Text(stringResource(R.string.websites_site_name)) })
            Text(stringResource(R.string.websites_site_bindings))
            draft.bindings.forEachIndexed { index, binding ->
                OutlinedTextField(binding.domain, { text -> model.updateSiteDraft(draft.copy(bindings = draft.bindings.mapIndexed { i, value -> if (i == index) value.copy(domain = text) else value })) },
                    enabled = !locked, singleLine = true, modifier = Modifier.fillMaxWidth(), label = { Text(stringResource(R.string.websites_domain)) })
                OutlinedTextField(binding.port, { text -> model.updateSiteDraft(draft.copy(bindings = draft.bindings.mapIndexed { i, value -> if (i == index) value.copy(port = text) else value })) },
                    enabled = !locked, singleLine = true, label = { Text(stringResource(R.string.websites_site_port)) })
                if (draft.bindings.size > 1) TextButton(enabled = !locked, onClick = { model.updateSiteDraft(draft.copy(bindings = draft.bindings.filterIndexed { i, _ -> i != index })) }) { Text(stringResource(R.string.websites_site_remove_binding)) }
            }
            OutlinedButton(enabled = !locked && draft.bindings.size < 20, onClick = { model.updateSiteDraft(draft.copy(bindings = draft.bindings + SiteBindingDraft())) }) { Text(stringResource(R.string.websites_site_add_binding)) }
            if (!locked) RemotePathField(draft.rootPath, { model.updateSiteDraft(draft.copy(rootPath = it)) }, R.string.websites_site_root, RemotePathKind.Directory)
            else Text(draft.rootPath)
            SiteCheck(draft.spaFallback, R.string.websites_site_spa, !locked) { model.updateSiteDraft(draft.copy(spaFallback = it)) }
            SiteCheck(draft.grantReadAccess, R.string.websites_site_grant_read, !locked) { model.updateSiteDraft(draft.copy(grantReadAccess = it)) }
            Text(stringResource(R.string.websites_site_routes))
            draft.routes.forEachIndexed { index, route ->
                OutlinedTextField(route.path, { text -> model.updateSiteDraft(draft.copy(routes = draft.routes.mapIndexed { i, value -> if (i == index) value.copy(path = text) else value })) },
                    enabled = !locked, singleLine = true, label = { Text(stringResource(R.string.websites_site_route_path)) })
                OutlinedTextField(route.upstream, { text -> model.updateSiteDraft(draft.copy(routes = draft.routes.mapIndexed { i, value -> if (i == index) value.copy(upstream = text) else value })) },
                    enabled = !locked, singleLine = true, modifier = Modifier.fillMaxWidth(), label = { Text(stringResource(R.string.websites_site_upstream)) })
                SiteCheck(route.disableBuffering, R.string.websites_site_disable_buffering, !locked) { checked ->
                    model.updateSiteDraft(draft.copy(routes = draft.routes.mapIndexed { i, value -> if (i == index) value.copy(disableBuffering = checked) else value }))
                }
                TextButton(enabled = !locked, onClick = { model.updateSiteDraft(draft.copy(routes = draft.routes.filterIndexed { i, _ -> i != index })) }) { Text(stringResource(R.string.websites_site_remove_route)) }
            }
            OutlinedButton(enabled = !locked, onClick = { model.updateSiteDraft(draft.copy(routes = draft.routes + SiteRouteDraft())) }) { Text(stringResource(R.string.websites_site_add_route)) }
            SiteCheck(draft.httpsEnabled, R.string.websites_site_https, !locked) { model.updateSiteDraft(draft.copy(httpsEnabled = it, redirectHttpToHttps = if (it) draft.redirectHttpToHttps else false)) }
            SiteCheck(draft.redirectHttpToHttps, R.string.websites_site_redirect, !locked && draft.httpsEnabled) { model.updateSiteDraft(draft.copy(redirectHttpToHttps = it)) }
            SiteCheck(draft.ipv6Enabled, R.string.websites_site_ipv6, !locked) { model.updateSiteDraft(draft.copy(ipv6Enabled = it)) }
            SiteCheck(draft.useServerCertificate, R.string.websites_site_server_certificate, !locked) { model.updateSiteDraft(draft.copy(useServerCertificate = it)) }
            if (draft.useServerCertificate) {
                if (!locked) {
                    RemotePathField(draft.certificatePath, { model.updateSiteDraft(draft.copy(certificatePath = it)) }, R.string.websites_site_certificate_path, RemotePathKind.File)
                    RemotePathField(draft.privateKeyPath, { model.updateSiteDraft(draft.copy(privateKeyPath = it)) }, R.string.websites_site_key_path, RemotePathKind.File)
                } else { Text(draft.certificatePath); Text(draft.privateKeyPath) }
            } else {
                ManagedCertificatePicker(state.certificates, draft.bindings.map { it.domain }, draft.certificateId, !locked) {
                    model.updateSiteDraft(draft.copy(certificateId = it))
                }
                PageActionRow(refresh = {
                    TextButton(enabled = !state.busy, onClick = model::refreshCertificates) { ActionLabel(R.string.common_refresh) }
        })
            }
            Text(stringResource(R.string.websites_site_tls_note), style = MaterialTheme.typography.bodySmall)
            if (draft.request() == null) Text(stringResource(R.string.websites_site_validation), color = MaterialTheme.colorScheme.error)

            RefreshProgressIndicator(visible = state.busy)
            if (draft.expectedUpdatedAt != null) {
                TextButton(enabled = !state.busy, onClick = { model.inspectSites(draft.serverId) }) { Text(stringResource(R.string.websites_site_inspect)) }
                if (!pending && (state.sites[draft.serverId] as? ApiResult.Success)?.value?.records?.any { it.id == draft.id } == true)
                    TextButton(enabled = !state.busy, onClick = {
                        if (changed) review = SiteReview.Reload else model.reloadSiteDraft()
                    }) { Text(stringResource(R.string.websites_site_reload)) }
            }
        } },
        confirmButton = { Button(enabled = !state.busy && draft.request() != null && (!draft.httpsEnabled || draft.useServerCertificate || certificateSelectionProblem(state.certificates, draft.certificateId, draft.bindings.map { it.domain }) == null), onClick = { review = SiteReview.Apply }) { Text(stringResource(if (pending) R.string.common_retry else R.string.common_save)) } },
        dismissButton = { TextButton(enabled = !state.busy, onClick = ::close) { Text(stringResource(R.string.common_close)) } })
    review?.let { choice ->
        val publication = if (choice == SiteReview.Apply)
            publicationReview(model, state, draft.serverId, draft.request(), null) else null
        AlertDialog(
            onDismissRequest = { review = null },
            title = { Text(stringResource(choice.action)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                    Text(draft.name.trim().ifEmpty { draft.id }, style = MaterialTheme.typography.titleMedium)
                    if (choice == SiteReview.Apply) ReviewStatus(publication)
                    Text(stringResource(if (choice == SiteReview.Discard && pending)
                        R.string.websites_site_discard_pending else choice.message))
                }
            },
            confirmButton = {
                Button(enabled = !state.busy && (choice != SiteReview.Apply || publication?.current() == true), onClick = {
                    review = null
                    when (choice) {
                        SiteReview.Apply -> publication?.let(model::saveSite)
                        SiteReview.Reload -> model.reloadSiteDraft()
                        SiteReview.Discard -> model.closeSiteDraft()
                    }
                }) { Text(stringResource(choice.action)) }
            },
            dismissButton = { TextButton(onClick = { review = null }) { Text(stringResource(R.string.common_cancel)) } }
        )
    }
}
@Composable
private fun SiteCheck(checked: Boolean, label: Int, enabled: Boolean, update: (Boolean) -> Unit) {
    CheckboxOption(checked, stringResource(label), enabled, update)
}

@Composable
internal fun publicationReview(model: NginxViewModel, state: NginxState, server: String,
    definition: WebServerSiteRequest?, withdrawn: WebServerSite?): PublicationReview? {
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    val active by lifecycle.currentStateFlow.collectAsState()
    val resumed = active.isAtLeast(androidx.lifecycle.Lifecycle.State.RESUMED)
    var review by remember(model.sessionEpoch, state.requestVersion, state.sites[server], definition, withdrawn, resumed) {
        mutableStateOf<PublicationReview?>(null)
    }
    LaunchedEffect(model.sessionEpoch, state.requestVersion, state.sites[server], definition, withdrawn, resumed) {
        if (!resumed || definition == null && withdrawn == null) return@LaunchedEffect
        val accepted = try { model.previewSite(server, definition, withdrawn) }
            catch (cancelled: kotlinx.coroutines.CancellationException) { throw cancelled }
            catch (_: Exception) { null } ?: return@LaunchedEffect
        review = accepted
        kotlinx.coroutines.delay((accepted.expiry * 1000 - System.currentTimeMillis()).coerceIn(0L, 360000L))
        review = null
    }
    return review
}

@Composable
internal fun ReviewStatus(review: PublicationReview?) {
    if (review == null) Text(stringResource(R.string.nginx_publication_wait))
    else {
        Text(stringResource(R.string.nginx_publication_deadline,
            java.text.DateFormat.getTimeInstance().format(java.util.Date(review.expiry * 1000))))
        if (review.intent.definition?.grantNginxReadAccess == true) Text(stringResource(R.string.websites_site_grant_read))
    }
}
