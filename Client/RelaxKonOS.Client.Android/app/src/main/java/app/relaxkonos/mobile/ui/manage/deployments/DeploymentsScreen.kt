package app.relaxkonos.mobile.ui.manage.deployments

import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.compose.currentStateAsState
import app.relaxkonos.mobile.ui.common.rememberUsageOpenDocument

import androidx.compose.runtime.saveable.rememberSaveable
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.window.SecureFlagPolicy
import androidx.compose.ui.unit.dp
import androidx.compose.ui.res.stringResource
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.text.input.KeyboardType
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.layout.LayoutState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.data.DeploymentBrowser
import app.relaxkonos.mobile.data.DeploymentBrowserState
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.theme.Spacing
import java.text.DateFormat
import java.util.Date
import kotlinx.coroutines.launch

@Composable
fun DeploymentsScreen(
    layoutState: LayoutState,
    showDetail: Boolean,
    onOpenDetail: () -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    initialApplicationId: String? = null,
) {
    val viewModel: DeploymentsViewModel = viewModel()
    val browser = viewModel.browser
    val state by browser.state.collectAsStateWithLifecycle()
    val expanded = layoutState == LayoutState.Expanded
    val available = state.owner?.capabilities?.contains(ServerCapabilities.APPLICATION_DEPLOYMENTS) == true
    LaunchedEffect(state.owner, initialApplicationId) {
        if (available && initialApplicationId != null) browser.select(initialApplicationId)
    }
    val ownerKey = DeploymentOwnerKey(state.owner)
    var showCreate by remember(ownerKey) { mutableStateOf(false) }
    var showCatalog by remember(ownerKey) { mutableStateOf(false) }
    Column(modifier.fillMaxSize().padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        ScreenHeader(
            title = stringResource(R.string.deployments_title),
            subtitle = state.owner?.let { "${it.userName} · ${it.workspaceName}" },
            onBack = onBack,
            trailing = {
                FlowRow(
                    horizontalArrangement = Arrangement.End,
                    verticalArrangement = Arrangement.spacedBy(Spacing.xs),
                ) {
                    TextButton(onClick = { showCatalog = true }, enabled = available && state.catalog is ApiResult.Success && !state.submitting) {
                        Text(stringResource(R.string.catalog_install_from_template))
                    }
                    TextButton(onClick = { viewModel.clearStagedArchive(); showCreate = true }, enabled = available && state.templates is ApiResult.Success && !state.submitting) {
                        Text(stringResource(R.string.deployments_create_application))
                    }
                    state.owner?.let { active ->
                        androidx.compose.runtime.key(ownerKey) {
                            RetainedVolumeAction(browser, active, available && browser.canManageVolumes(active))
                        }
                        androidx.compose.runtime.key(ownerKey, state.checkedAtMillis) {
                            val existing = (state.applications as? ApiResult.Success)?.value
                            DescriptorTransfer(active, available && existing != null && !state.loading && !state.detailLoading &&
                                !state.submitting && state.pendingControls.isEmpty() && !state.controlStorageUnavailable,
                                existing = existing.orEmpty(), refresh = browser::refresh)
                        }
                    }
                    TextButton(onClick = browser::refresh, enabled = available && !state.loading && !state.detailLoading && !state.submitting) {
                        ActionLabel(R.string.common_refresh)
                    }
                }
            },
        )
        if (!available) {
            EmptyHint(stringResource(R.string.error_capability_missing))
            return@Column
        }
        state.submission?.let { result ->
            when (result) {
                is ApiResult.Success -> Text(stringResource(R.string.deployments_queued, result.value.operationId), color = MaterialTheme.colorScheme.primary)
                else -> OperationMessageDialog(result.deploymentFailure().text(), eventKey = state.submissionVersion to result)
            }
        }
        if (state.pendingRemoval != null && !state.submitting) {
            Text(stringResource(R.string.catalog_removal_unknown), color = MaterialTheme.colorScheme.error)
            TextButton(onClick = browser::checkRemoval) { Text(stringResource(R.string.catalog_removal_receipt)) }
        }
        state.removalOutcome?.let { removed ->
            AlertDialog(onDismissRequest = browser::dismissRemovalOutcome,
                text = { Text(stringResource(if (removed) R.string.catalog_removal_done else R.string.catalog_removal_refused)) },
                confirmButton = { TextButton(onClick = browser::dismissRemovalOutcome) { Text(stringResource(R.string.deployments_confirm)) } })
        }
        DeploymentControlRecovery(state, browser::retryControl)
        if (expanded) {
            Row(Modifier.weight(1f), horizontalArrangement = Arrangement.spacedBy(Spacing.lg)) {
                DeploymentList(state, { browser.select(it) }, Modifier.weight(1f))
                DeploymentDetail(state, browser, viewModel, Modifier.weight(1.2f))
            }
        } else if (showDetail) {
            DeploymentDetail(state, browser, viewModel, Modifier.weight(1f))
        } else {
            DeploymentList(state, { browser.select(it); onOpenDetail() }, Modifier.weight(1f))
        }
    }
    if (showCreate) {
        val templates = (state.templates as? ApiResult.Success)?.value.orEmpty()
        DeploymentCreateDialog(
            templates = templates,
            submitting = state.submitting,
            submission = state.submission,
            definitionSubmission = state.definitionSubmission,
            snapshot = (state.detail as? ApiResult.Success)?.value,
            diagnostics = (state.operationDiagnostics as? ApiResult.Success)?.value,
            stagedArchive = state.stagedArchive,
            archiveStaging = state.archiveStaging,
            imageTags = state.imageTags,
            imageTagsRepository = state.imageTagsRepository,
            imageTagsLoading = state.imageTagsLoading,
            onLookupImageTags = browser::lookupImageTags,
            onDismiss = { if (!state.submitting) showCreate = false },
            onImageSubmit = { definition, image -> browser.createImage(definition, image) },
            onDefinitionSubmit = { image, archive -> browser.createDefinition(image, archive) },
            onArchiveStage = viewModel::stageArchive,
            onServerArchiveStage = viewModel::stageServerArchive,
            onClearArchive = viewModel::clearStagedArchive,
            onArchiveSubmit = browser::createArchive,
        )
    }
    val catalogOwner = state.owner
    if (showCatalog && catalogOwner != null) {
        CatalogInstallDialog(
            templates = (state.catalog as? ApiResult.Success)?.value.orEmpty(),
            capabilities = state.owner?.capabilities.orEmpty(),
            runtime = (state.runtime as? ApiResult.Success)?.value,
            submitting = state.submitting,
            onDismiss = { if (!state.submitting) showCatalog = false },
            onPreview = { template, port -> browser.previewCatalogTopology(catalogOwner, template, port) },
            onInstall = { template, name, port, fields, topology ->
                browser.installCatalog(catalogOwner, template, name, port, fields, topology)
                showCatalog = false
            },
        )
    }
}

@Composable
@OptIn(ExperimentalMaterial3Api::class)
private fun CatalogInstallDialog(
    templates: List<CatalogTemplate>, capabilities: Set<String>, runtime: DeploymentRuntime?, submitting: Boolean, onDismiss: () -> Unit,
    onPreview: suspend (CatalogTemplate, Int) -> ApiResult<CatalogTopology>,
    onInstall: (CatalogTemplate, String, Int, List<CatalogFieldValue>, CatalogTopology?) -> Unit,
) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val lifecycleState by lifecycle.currentStateAsState()
    val resumed = lifecycleState.isAtLeast(Lifecycle.State.RESUMED)
    var selectedId by remember(templates) { mutableStateOf(templates.firstOrNull()?.id) }
    val template = templates.firstOrNull { it.id == selectedId }
    var name by remember(template) { mutableStateOf("") }
    var hostPort by remember(template) { mutableStateOf("") }
    val parsedHostPort = hostPort.toIntOrNull()?.takeIf { it in 1..65535 }
    var values by remember(template) { mutableStateOf(template?.fields?.associate { it.id to (it.defaultValue ?: "") }.orEmpty()) }
    var previewRequested by remember(template, parsedHostPort, capabilities, runtime, resumed) { mutableStateOf(false) }
    var preview by remember(template, parsedHostPort, capabilities, runtime, resumed) { mutableStateOf<ApiResult<CatalogTopology>?>(null) }
    LaunchedEffect(template, parsedHostPort, capabilities, runtime, resumed, previewRequested) {
        if (resumed && previewRequested && template != null && parsedHostPort != null) {
            preview = onPreview(template, parsedHostPort)
            previewRequested = false
        }
    }
    val topology = (preview as? ApiResult.Success)?.value
    val compatibility = template?.compatibility(capabilities, runtime)
    val supported = compatibility?.canInstall == true
    val complete = template?.fields?.all { !it.required || values[it.id].isNullOrBlank().not() } == true
    val validValues = template?.fields?.all { field ->
        field.type != "number" || values[field.id].isNullOrBlank() || values[field.id]?.toDoubleOrNull() != null
    } == true
    Dialog(
        onDismissRequest = { if (!submitting) onDismiss() },
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false),
    ) {
        Surface(modifier = Modifier.fillMaxSize().safeDrawingPadding(), color = MaterialTheme.colorScheme.surface) {
            Column(Modifier.fillMaxSize()) {
                ScreenHeader(
                    title = stringResource(R.string.catalog_title),
                    onBack = if (!submitting) onDismiss else null,
                    modifier = Modifier.padding(horizontal = Spacing.lg, vertical = Spacing.md),
                )
                Column(
                    Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = Spacing.lg),
                    verticalArrangement = Arrangement.spacedBy(Spacing.md),
                ) {
            Text(stringResource(R.string.catalog_note), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm), verticalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                templates.forEach { option ->
                    FilterChip(selected = option.id == selectedId, onClick = { selectedId = option.id }, label = { Text(option.purpose) })
                }
            }
            template?.let { selected ->
                Text(selected.description)
                Text(stringResource(R.string.catalog_version, selected.version), style = MaterialTheme.typography.bodySmall)
                Text(stringResource(R.string.catalog_source, selected.publisher, selected.source), style = MaterialTheme.typography.bodySmall)
                Text(stringResource(R.string.catalog_access, selected.accessPath ?: "/", selected.containerPort), style = MaterialTheme.typography.bodySmall)
                Text(stringResource(R.string.catalog_resources, selected.minimumResources.cpuCores ?: 0.0,
                    (selected.minimumResources.memoryBytes ?: 0L) / (1024L * 1024L)), style = MaterialTheme.typography.bodySmall)
                if (selected.volumes.isNotEmpty()) Text(stringResource(R.string.catalog_data, selected.volumes.joinToString { it.containerPath }), style = MaterialTheme.typography.bodySmall)
                compatibility?.blockers?.forEach { blocker ->
                    Text(catalogBlockerText(blocker), color = MaterialTheme.colorScheme.error)
                }
                OutlinedTextField(name, { name = it }, label = { Text(stringResource(R.string.deployments_name)) }, singleLine = true,
                    modifier = Modifier.fillMaxWidth())
                OutlinedTextField(hostPort, { hostPort = it }, label = { Text(stringResource(R.string.deployments_host_port)) }, singleLine = true,
                    supportingText = { Text(stringResource(R.string.deployments_host_port_note)) }, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    modifier = Modifier.fillMaxWidth())
                if (selected.requiresTopology) {
                    OutlinedButton(
                        onClick = { preview = null; previewRequested = true },
                        enabled = resumed && supported && parsedHostPort != null && !previewRequested && !submitting,
                    ) { Text(stringResource(R.string.catalog_preview_topology)) }
                    if (previewRequested) WaitingBar(Modifier.fillMaxWidth())
                    if (preview != null && topology == null) {
                        Text(stringResource(R.string.catalog_preview_failed), color = MaterialTheme.colorScheme.error)
                    }
                    topology?.let { plan ->
                        Text("${plan.bindAddress}:${plan.hostPort}${plan.healthPath} → ${plan.webService}")
                        plan.services.forEach { service ->
                            Text("${service.id} · ${service.imageReference} · ${service.containerPort}")
                            if (service.dependsOn.isNotEmpty()) Text(stringResource(R.string.catalog_topology_dependencies, service.dependsOn.joinToString()))
                            service.volumes.forEach { volume -> Text("${volume.name} → ${volume.containerPath}") }
                        }
                    }
                }
                selected.fields.forEach { field ->
                    if (field.type == "enum") {
                        Text(field.label(), style = MaterialTheme.typography.labelLarge)
                        Row(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                            field.options.forEach { option ->
                                FilterChip(selected = values[field.id] == option, onClick = { values = values + (field.id to option) }, label = { Text(option) })
                            }
                        }
                        field.help?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant) }
                    } else {
                        OutlinedTextField(values[field.id].orEmpty(), { values = values + (field.id to it) },
                            label = { Text(field.label()) }, supportingText = field.help?.let { { Text(it) } }, singleLine = true,
                            isError = field.type == "number" && values[field.id].isNullOrBlank().not() && values[field.id]?.toDoubleOrNull() == null,
                            keyboardOptions = if (field.type == "number") KeyboardOptions(keyboardType = KeyboardType.Decimal) else KeyboardOptions.Default,
                            visualTransformation = if (field.type == "secret") androidx.compose.ui.text.input.PasswordVisualTransformation()
                                else androidx.compose.ui.text.input.VisualTransformation.None,
                            modifier = Modifier.fillMaxWidth())
                    }
                }
                Text(selected.maintenanceNotes, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
                }
                HorizontalDivider()
                FlowRow(
                    modifier = Modifier.fillMaxWidth().padding(Spacing.lg),
                    horizontalArrangement = Arrangement.End,
                    verticalArrangement = Arrangement.spacedBy(Spacing.xs),
                ) {
                    TextButton(onClick = onDismiss, enabled = !submitting) { Text(stringResource(R.string.common_cancel)) }
                    template?.let { selected ->
                        Button(onClick = {
                            val port = parsedHostPort ?: return@Button
                            if (lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) {
                                val fields = selected.fields.mapNotNull { field -> values[field.id]?.let { CatalogFieldValue(field.id, it) } }
                                onInstall(selected, name, port, fields, topology)
                            }
                        }, enabled = resumed && supported && complete && validValues && name.isNotBlank() && parsedHostPort != null && !submitting &&
                                (!selected.requiresTopology || topology?.matches(selected, parsedHostPort) == true)) { Text(stringResource(R.string.catalog_install)) }
                    }
                }
            }
        }
    }
}

@Composable
internal fun DeploymentWizardLayout(scroll: ScrollState, modifier: Modifier, content: @Composable (Modifier) -> Unit) {
    BoxWithConstraints(modifier.fillMaxSize()) {
        // In a short window the header and actions would leave no room for the fields.
        val short = maxHeight < 320.dp * LocalDensity.current.fontScale.coerceAtLeast(1f)
        Column(if (short) Modifier.fillMaxSize().verticalScroll(scroll) else Modifier.fillMaxSize()) {
            content(if (short) Modifier else Modifier.weight(1f).verticalScroll(scroll))
        }
    }
}

@Composable
@OptIn(ExperimentalMaterial3Api::class)
internal fun DeploymentCreateDialog(
    templates: List<DeploymentTemplate>,
    submitting: Boolean,
    submission: ApiResult<DeploymentOperation>?,
    definitionSubmission: ApiResult<DeploymentApplication>?,
    snapshot: DeploymentSnapshot?,
    diagnostics: DeploymentOperationDiagnostics?,
    stagedArchive: ApiResult<DeploymentArchive>?,
    archiveStaging: Boolean,
    imageTags: ApiResult<DeploymentImageTags>?,
    imageTagsRepository: String?,
    imageTagsLoading: Boolean,
    onLookupImageTags: (String) -> Unit,
    onDismiss: () -> Unit,
    onImageSubmit: (ImageDeploymentDefinition, DeploymentRevisionSource) -> Unit,
    onDefinitionSubmit: (ImageDeploymentDefinition?, ArchiveDeploymentDefinition?) -> Unit,
    onArchiveStage: (Uri) -> Unit,
    onServerArchiveStage: (String) -> Unit,
    onClearArchive: () -> Unit,
    onArchiveSubmit: (ArchiveDeploymentDefinition, String) -> Unit,
    modifier: Modifier = Modifier,
) {
    // A list refresh after submission must not reset the wizard while its progress step is open.
    val form = remember { DeploymentCreateForm(templates) }
    var sourceMenuExpanded by remember { mutableStateOf(false) }
    var showServerArchivePicker by remember { mutableStateOf(false) }
    var attemptedNext by remember { mutableStateOf(false) }
    val pickArchive = rememberLauncherForActivityResult(rememberUsageOpenDocument("DeploymentsScreen.archive")) { uri ->
        if (uri != null) {
            form.archiveName = ""
            onClearArchive()
            onArchiveStage(uri)
        }
    }
    LaunchedEffect(stagedArchive) {
        form.archiveName = (stagedArchive as? ApiResult.Success)?.value?.fileName.orEmpty()
    }
    val stepTitles = listOf(
        R.string.deployments_step_source, R.string.deployments_step_entry, R.string.deployments_step_runtime,
        R.string.deployments_step_configuration, R.string.deployments_step_proxy,
        if (form.deployNow) R.string.deployments_step_preview else R.string.deployments_review_definition,
        if (form.deployNow) R.string.deployments_step_progress else R.string.deployments_definition_result,
    )
    val problem = if (attemptedNext) form.problemAt(form.step) else null
    val accepted = form.step == 6 &&
        (if (form.deployNow) submission is ApiResult.Success else definitionSubmission is ApiResult.Success)
    DraftCloseGuard(!submitting && !archiveStaging, !accepted && form.dirty, onDismiss, form,
        form.name.trim().ifEmpty { stringResource(R.string.deployments_create_title) }) { requestClose ->
    Dialog(
        onDismissRequest = requestClose,
        properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false),
    ) {
        Surface(modifier = Modifier.fillMaxSize().safeDrawingPadding(), color = MaterialTheme.colorScheme.surface) {
            DeploymentWizardLayout(key(form.step) { rememberScrollState() }, modifier) { body ->
                ScreenHeader(
                    title = stringResource(stepTitles[form.step]),
                    compact = true,
                    inlineTrailing = true,
                    trailing = { Text("${form.stepNumber} / ${form.stepCount}", style = MaterialTheme.typography.labelLarge) },
                    onBack = if (!submitting && !archiveStaging) requestClose else null,
                    modifier = Modifier.padding(horizontal = Spacing.lg, vertical = Spacing.md),
                )
                Column(
                    body.padding(horizontal = Spacing.lg),
                    verticalArrangement = Arrangement.spacedBy(Spacing.md),
                ) {
                    when (form.step) {
                        0 -> {
                            OutlinedTextField(form.name, { form.name = it }, label = { Text(stringResource(R.string.deployments_name)) },
                                singleLine = true, modifier = Modifier.fillMaxWidth())
                            Text(stringResource(R.string.deployments_name_rule), style = MaterialTheme.typography.bodySmall)
                            ExposedDropdownMenuBox(expanded = sourceMenuExpanded, onExpandedChange = { sourceMenuExpanded = it }) {
                                OutlinedTextField(value = form.template?.let { label(it.sourceKind) }.orEmpty(), onValueChange = {},
                                    readOnly = true, label = { Text(stringResource(R.string.deployments_source_selector)) },
                                    trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(expanded = sourceMenuExpanded) },
                                    modifier = Modifier.menuAnchor(ExposedDropdownMenuAnchorType.PrimaryNotEditable).fillMaxWidth())
                                ExposedDropdownMenu(expanded = sourceMenuExpanded, onDismissRequest = { sourceMenuExpanded = false }) {
                                    templates.forEach { option -> DropdownMenuItem(text = { Text(label(option.sourceKind)) }, onClick = {
                                        form.selectSource(option.sourceKind)
                                        onClearArchive()
                                        sourceMenuExpanded = false
                                    }) }
                                }
                            }
                            FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                listOf("web" to R.string.deployment_web, "worker" to R.string.deployment_worker).forEach { (kind, title) ->
                                    FilterChip(selected = form.workload == kind, onClick = { form.selectWorkload(kind) }, label = { Text(stringResource(title)) })
                                }
                            }
                            CheckboxOption(form.deployNow, stringResource(R.string.deployments_deploy_now),
                                !submitting && !archiveStaging, form::chooseDeployment)
                        }
                        1 -> {
                            if (form.template?.requiresImageReference == true) {
                                OutlinedTextField(form.image, { form.image = it }, label = { Text(stringResource(R.string.deployments_image_reference)) },
                                    supportingText = { Text(stringResource(R.string.deployments_image_version_note)) },
                                    singleLine = true, modifier = Modifier.fillMaxWidth())
                                OutlinedButton(onClick = { onLookupImageTags(form.image) }, enabled = form.image.isNotBlank() && !imageTagsLoading) {
                                    Text(stringResource(R.string.deployments_lookup_tags))
                                }
                                RefreshProgressIndicator(visible = imageTagsLoading && imageTagsRepository == form.image)
                                if (imageTagsRepository == form.image) when (val result = imageTags) {
                                    is ApiResult.Success -> if (result.value.available) {
                                        FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                            result.value.tags.forEach { tag -> FilterChip(selected = form.image == tag.imageReference,
                                                onClick = { form.image = tag.imageReference }, label = { Text(tag.tag) }) }
                                        }
                                    } else Text(stringResource(R.string.deployments_tags_unavailable), style = MaterialTheme.typography.bodySmall)
                                    null -> Unit
                                    else -> OperationMessageDialog(result.deploymentFailure().text(), eventKey = result)
                                }
                            }
                            if (form.isArchive) {
                                Text(stringResource(R.string.deployments_archive_note), style = MaterialTheme.typography.bodySmall)
                                FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                    OutlinedButton(onClick = { pickArchive.launch(arrayOf("application/zip", "application/java-archive", "application/octet-stream")) }) {
                                        Text(stringResource(R.string.deployments_choose_archive))
                                    }
                                    OutlinedButton(onClick = { showServerArchivePicker = true }) {
                                        Text(stringResource(R.string.deployments_choose_server_archive))
                                    }
                                }
                                if (archiveStaging) {
                                    WaitingBar(Modifier.fillMaxWidth())
                                    TextButton(onClick = onClearArchive) { Text(stringResource(R.string.common_cancel)) }
                                }
                                if (form.archiveName.isNotBlank()) Text(form.archiveName)
                                if (stagedArchive != null && stagedArchive !is ApiResult.Success)
                                    OperationMessageDialog(stagedArchive.deploymentFailure().text(), eventKey = stagedArchive)
                                OutlinedTextField(form.baseImage, { form.baseImage = it }, label = { Text(stringResource(R.string.deployments_base_image)) },
                                    singleLine = true, modifier = Modifier.fillMaxWidth())
                                OutlinedTextField(form.programEntry, { form.programEntry = it }, label = { Text(stringResource(R.string.deployments_program_entry)) },
                                    singleLine = true, modifier = Modifier.fillMaxWidth())
                                if (form.template?.supportsSelfContained == true) {
                                    CheckboxOption(form.selfContained, stringResource(R.string.deployments_self_contained), !submitting) { form.selfContained = it }
                                }
                            }
                            OutlinedTextField(
                                form.arguments, { form.arguments = it },
                                label = { Text(stringResource(R.string.deployments_arguments)) },
                                supportingText = { Text(stringResource(R.string.deployments_argument_rules)) },
                                isError = problem == "arguments", minLines = 2, maxLines = 5,
                                modifier = Modifier.fillMaxWidth(),
                            )
                            if (form.isArchive) OutlinedTextField(form.runtimeVersion, { form.runtimeVersion = it },
                                label = { Text(stringResource(R.string.deployments_runtime_version)) },
                                singleLine = true, modifier = Modifier.fillMaxWidth())
                        }
                        2 -> {
                            OutlinedTextField(form.port, { form.port = it }, label = { Text(stringResource(R.string.deployments_container_port)) },
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), singleLine = true, modifier = Modifier.fillMaxWidth())
                            OutlinedTextField(form.hostPort, { form.hostPort = it }, label = { Text(stringResource(R.string.deployments_host_port)) },
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), singleLine = true, modifier = Modifier.fillMaxWidth())
                            OutlinedTextField(form.bindAddress, { form.bindAddress = it }, label = { Text(stringResource(R.string.deployments_bind_address)) },
                                singleLine = true, modifier = Modifier.fillMaxWidth())
                            FlowRow(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                listOf("http", "process").forEach { level ->
                                    FilterChip(selected = form.readiness == level, onClick = { form.readiness = level }, label = { Text(label(level)) })
                                }
                            }
                            if (form.readiness == "http") OutlinedTextField(form.healthPath, { form.healthPath = it },
                                label = { Text(stringResource(R.string.deployments_health_path)) }, singleLine = true, modifier = Modifier.fillMaxWidth())
                            Text(stringResource(R.string.deployments_host_port_note), style = MaterialTheme.typography.bodySmall)
                        }
                        3 -> {
                            Text(stringResource(R.string.deployments_configuration), style = MaterialTheme.typography.titleSmall)
                            form.configuration.forEach { entry ->
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Text("${entry.name}=${entry.value}", style = MaterialTheme.typography.bodySmall, modifier = Modifier.weight(1f))
                                    TextButton(onClick = { form.configuration.remove(entry) }) { ActionLabel(R.string.common_delete) }
                                }
                            }
                            OutlinedTextField(form.configurationName, { form.configurationName = it }, label = { Text(stringResource(R.string.deployments_configuration_name)) },
                                singleLine = true, modifier = Modifier.fillMaxWidth())
                            OutlinedTextField(form.configurationValue, { form.configurationValue = it }, label = { Text(stringResource(R.string.deployments_configuration_value)) },
                                singleLine = true, visualTransformation = androidx.compose.ui.text.input.VisualTransformation.None, modifier = Modifier.fillMaxWidth())
                            Column {
                                CheckboxOption(form.configurationSecret, stringResource(R.string.deployments_configuration_secret), !submitting) { form.configurationSecret = it }
                                TextButton(onClick = form::addConfiguration, enabled = form.configurationName.isNotBlank()) {
                                    Text(stringResource(R.string.deployments_configuration_add))
                                }
                            }
                            OutlinedTextField(form.volumes, { form.volumes = it }, label = { Text(stringResource(R.string.deployments_volumes)) },
                                supportingText = { Text(stringResource(R.string.deployments_volumes_hint)) }, minLines = 2, modifier = Modifier.fillMaxWidth())
                            OutlinedTextField(form.cpuCores, { form.cpuCores = it }, label = { Text(stringResource(R.string.deployments_cpu)) },
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal), singleLine = true, modifier = Modifier.fillMaxWidth())
                            OutlinedTextField(form.memoryMegabytes, { form.memoryMegabytes = it }, label = { Text(stringResource(R.string.deployments_memory)) },
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), singleLine = true, modifier = Modifier.fillMaxWidth())
                            OutlinedTextField(form.pidsLimit, { form.pidsLimit = it }, label = { Text(stringResource(R.string.deployments_pids)) },
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), singleLine = true, modifier = Modifier.fillMaxWidth())
                        }
                        4 -> {
                            OutlinedTextField(form.siteId, { form.siteId = it }, label = { Text(stringResource(R.string.deployments_site)) },
                                singleLine = true, modifier = Modifier.fillMaxWidth())
                            Text(stringResource(R.string.deployments_site_note), style = MaterialTheme.typography.bodySmall)
                        }
                        5 -> {
                            SectionCard(title = form.name.trim()) {
                                Text(stringResource(R.string.deployments_source, label(form.sourceKind)))
                                if (form.deployNow) {
                                    Text(if (form.isArchive) form.archiveName else form.image.trim())
                                    form.launchArguments.forEachIndexed { index, value ->
                                        Text(stringResource(R.string.deployments_revision_argument, index + 1) + " · “$value”")
                                    }
                                }
                                Text(stringResource(R.string.deployments_ports,
                                    form.parsedHostPort?.let { "${form.bindAddress.trim()}:$it" } ?: stringResource(R.string.deployments_unpublished),
                                    form.parsedPort!!))
                                Text(stringResource(R.string.deployments_workload, label(form.workload)))
                                Text(stringResource(R.string.deployments_readiness, label(form.readiness)))
                                if (form.readiness == "http") Text(form.healthPath.trim())
                                Text(stringResource(R.string.deployments_preview_counts, form.volumes.lines().count { it.isNotBlank() },
                                    form.configuration.count { !it.isSecret }, form.configuration.count { it.isSecret }))
                                if (form.siteId.isNotBlank()) Text("${stringResource(R.string.deployments_site)}: ${form.siteId.trim()}")
                            }
                        }
                        6 -> {
                            RefreshProgressIndicator(visible = submitting)
                            when (val result = submission) {
                                null -> if (form.deployNow) ActivityIndicator(stringResource(R.string.common_loading))
                                is ApiResult.Success -> {
                                    val operation = snapshot?.operations?.firstOrNull { it.operationId == result.value.operationId }
                                        ?: snapshot?.activeOperation?.takeIf { it.operationId == result.value.operationId } ?: result.value
                                    ExecutionStatusChip(label(operation.state), operation.state)
                                    Text(label(operation.stage))
                                    operation.progress?.let { LinearProgressIndicator(progress = { it / 100f }, modifier = Modifier.fillMaxWidth()) }
                                    operation.problemCode?.let { Text(deploymentProblem(it).text(), color = MaterialTheme.colorScheme.error) }
                                    Text(stringResource(R.string.deployments_operation_id, operation.operationId), style = MaterialTheme.typography.bodySmall)
                                    diagnostics?.takeIf { it.operationId == operation.operationId }?.let { output ->
                                        if (output.lines.isNotEmpty()) SectionCard(title = stringResource(R.string.deployments_operation_output)) {
                                            Text(output.lines.joinToString("\n"), style = MaterialTheme.typography.bodySmall)
                                            if (output.truncated) Text(stringResource(R.string.deployments_logs_truncated))
                                        }
                                    }
                                }
                                else -> OperationMessageDialog(result.deploymentFailure().text(), eventKey = result)
                            }
                            when (val saved = definitionSubmission) {
                                is ApiResult.Success -> Text(stringResource(R.string.deployments_definition_saved, saved.value.name))
                                null -> Unit
                                else -> OperationMessageDialog(saved.deploymentFailure().text(), eventKey = saved)
                            }
                        }
                    }
                }
                HorizontalDivider()
                if (problem != null) Text(
                    stringResource(R.string.deployments_step_error, wizardProblemField(problem)),
                    modifier = Modifier.padding(horizontal = Spacing.lg, vertical = Spacing.xs)
                        .semantics { liveRegion = LiveRegionMode.Polite },
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.error,
                )
                FlowRow(modifier = Modifier.fillMaxWidth().padding(horizontal = Spacing.lg, vertical = Spacing.sm), horizontalArrangement = Arrangement.End,
                    verticalArrangement = Arrangement.spacedBy(Spacing.xs)) {
                    if (form.step in 1..5) TextButton(enabled = !submitting && !archiveStaging, onClick = { form.back(); attemptedNext = false }) { Text(stringResource(R.string.common_back)) }
                    if (form.step < 5) Button(onClick = { attemptedNext = !form.next() }, enabled = !submitting && !archiveStaging) {
                        Text(stringResource(R.string.deployments_next))
                    }
                    if (form.step == 5) Button(onClick = {
                        val firstProblem = form.firstProblemStep()
                        if (firstProblem != null) {
                            form.goTo(firstProblem)
                            attemptedNext = true
                        } else {
                            form.showProgress()
                            if (!form.deployNow) {
                                if (form.isArchive) onDefinitionSubmit(null, form.archiveDefinition())
                                else onDefinitionSubmit(form.imageDefinition(), null)
                            } else if (form.isArchive) {
                                val reference = (stagedArchive as? ApiResult.Success)?.value?.referenceId
                                if (reference != null) onArchiveSubmit(form.archiveDefinition(), reference)
                            } else onImageSubmit(form.imageDefinition(), form.imageSource())
                        }
                    }, enabled = !submitting) { Text(stringResource(if (form.deployNow) R.string.deployments_create_and_deploy else R.string.deployments_save_definition)) }
                    if (form.step == 6) TextButton(onClick = requestClose, enabled = !submitting && !archiveStaging) { Text(stringResource(R.string.common_close)) }
                }
            }
        }
    }
    if (showServerArchivePicker) ServerArchivePicker(
        onDismiss = { showServerArchivePicker = false },
        onSelect = { path ->
            form.archiveName = ""
            onClearArchive()
            onServerArchiveStage(path)
            showServerArchivePicker = false
        },
    )
    }
}

@Composable
private fun wizardProblemField(problem: String): String = stringResource(when (problem) {
    "source" -> R.string.deployments_source_selector
    "name" -> R.string.deployments_name
    "image" -> R.string.deployments_image_reference
    "archive" -> R.string.deployments_choose_archive
    "entry" -> R.string.deployments_program_entry
    "runtime" -> R.string.deployments_runtime_version
    "arguments" -> R.string.deployments_arguments
    "containerPort" -> R.string.deployments_container_port
    "hostPort" -> R.string.deployments_host_port
    "healthPath" -> R.string.deployments_health_path
    "volumes" -> R.string.deployments_volumes
    "cpu" -> R.string.deployments_cpu
    "memory" -> R.string.deployments_memory
    "pids" -> R.string.deployments_pids
    "site" -> R.string.deployments_site
    else -> R.string.deployments_configuration
})

@Composable
internal fun ServerArchivePicker(onDismiss: () -> Unit, onSelect: (String) -> Unit) {
    RemotePathPicker(kind = RemotePathKind.File,
        title = R.string.deployments_server_archive_title,
        onDismiss = onDismiss,
        onSelect = onSelect,
        fileFilter = ::isDeploymentArchive,
        emptyMessage = R.string.deployments_server_archive_empty)
}

private fun isDeploymentArchive(name: String): Boolean = name.lowercase().let { it.endsWith(".zip") || it.endsWith(".jar") }

@Composable
internal fun DeploymentList(state: DeploymentBrowserState, onSelect: (String) -> Unit, modifier: Modifier) {
    LazyColumn(modifier.fillMaxSize(), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        item { Text(stringResource(R.string.deployments_image_deploy_note), style = MaterialTheme.typography.bodySmall) }
        item {
            SectionCard(title = stringResource(R.string.deployments_runtime)) {
                when (val runtime = state.runtime) {
                    is ApiResult.Success -> {
                        if (runtime.value.isAvailable) {
                            Text(stringResource(R.string.deployments_runtime_ready))
                            Text(listOfNotNull(runtime.value.serverVersion, runtime.value.operatingSystem, runtime.value.architecture).joinToString(" · "))
                        } else {
                            Text(deploymentProblem(runtime.value.problemCode).text(), color = MaterialTheme.colorScheme.error)
                        }
                    }
                    null -> Text(stringResource(if (ServerCapabilities.DOCKER !in state.owner!!.capabilities)
                        R.string.deployments_runtime_missing else R.string.common_loading))
                    else -> OperationMessageDialog(runtime.runtimeFailure().text(), eventKey = runtime)
                }
            }
        }
        state.owner?.executionEligibility?.takeIf { !it.available }?.let { eligibility ->
            item { ExecutionEligibilityNotice(eligibility.reason) }
        }
        item { RefreshProgressIndicator(visible = state.loading) }
        state.checkedAtMillis?.let { item { CheckedAt(it) } }
        if (state.pendingControls.isNotEmpty()) {
            item { Text(stringResource(R.string.deployments_control_recovery), style = MaterialTheme.typography.titleMedium) }
            items(state.pendingControls, key = { "pending:${it.applicationId}" }) { pending ->
                ListRow(title = pending.applicationId, subtitle = controlActionLabel(pending.kind),
                    selected = state.selectedId == pending.applicationId,
                    onClick = if (state.submitting) null else ({ onSelect(pending.applicationId) }))
            }
        }
        when (val result = state.applications) {
            is ApiResult.Success -> {
                if (result.value.isEmpty()) item { EmptyHint(stringResource(R.string.deployments_empty)) }
                items(result.value, key = { it.id }) { application ->
                    SectionGroup {
                        ListRow(
                            title = application.name,
                            subtitle = stringResource(R.string.deployments_actual, label(application.actualState)),
                            supporting = stringResource(R.string.deployments_revision, revisionLabel(application.currentRevisionNumber)),
                            selected = state.selectedId == application.id,
                            onClick = if (state.submitting) null else ({ onSelect(application.id) }),
                        )
                    }
                }
            }
            null -> Unit
            else -> item { OperationMessageDialog(result.deploymentFailure().text(), eventKey = result) }
        }
    }
}

@Composable
internal fun RetainedRemoval(browser: DeploymentBrowser, owner: SessionState.Active, app: DeploymentApplication,
    revision: String, enabled: Boolean) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val stage by lifecycle.currentStateAsState()
    if (!stage.isAtLeast(Lifecycle.State.RESUMED) || !owner.controller) return
    key(owner.sessionInstanceId, app.id, revision, app.updatedAt) {
        var reviewing by remember { mutableStateOf(false) }
        var review by remember { mutableStateOf<CatalogRemovalReview?>(null) }
        var failed by remember { mutableStateOf(false) }
        var visible by remember { mutableStateOf(true) }
        var epoch by remember { mutableIntStateOf(0) }
        DisposableEffect(lifecycle) {
            val observer = androidx.lifecycle.LifecycleEventObserver { _, event ->
                if (event == Lifecycle.Event.ON_PAUSE) {
                    epoch++
                    review = null
                    reviewing = false
                }
            }
            lifecycle.addObserver(observer)
            onDispose { visible = false; lifecycle.removeObserver(observer) }
        }
        val issued = epoch
        fun foreground() = visible && epoch == issued && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
        val scope = rememberCoroutineScope()
        val uninstall = remember(browser, owner) { CatalogUninstall(browser, owner, app.id, revision, scope) }
        CatalogUninstallAction(uninstall, enabled && !reviewing && review == null)
        TextButton(onClick = { reviewing = true; failed = false },
            enabled = enabled && !reviewing && !uninstall.busy && uninstall.review == null) {
            Text(stringResource(R.string.catalog_remove), color = MaterialTheme.colorScheme.error)
        }
        if (reviewing) {
            LinearProgressIndicator()
            LaunchedEffect(Unit) {
                val result = browser.reviewRemoval(owner, app.id, revision)
                if (foreground()) {
                    review = result
                    failed = result == null
                    reviewing = false
                }
            }
        }
        if (failed) Text(stringResource(R.string.catalog_removal_refused), color = MaterialTheme.colorScheme.error)
        review?.let { plan ->
            AlertDialog(
                onDismissRequest = { review = null },
                properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
                title = { Text(stringResource(R.string.catalog_remove)) },
                text = { Text(stringResource(R.string.catalog_removal_confirm, plan.name, plan.applicationId,
                    plan.revisionCount, plan.secretVersionCount, plan.preservedVolumeCount)) },
                confirmButton = {
                    TextButton(enabled = enabled, onClick = {
                        review = null
                        if (!plan.valid()) failed = true
                        else if (foreground()) browser.removeRetained(owner, plan, ::foreground)
                    }) { Text(stringResource(R.string.catalog_remove), color = MaterialTheme.colorScheme.error) }
                },
                dismissButton = {
                    TextButton(onClick = { review = null }) { Text(stringResource(R.string.common_cancel)) }
                },
            )
        }
    }
}

@Composable
private fun DeploymentDetail(state: DeploymentBrowserState, browser: DeploymentBrowser, viewModel: DeploymentsViewModel, modifier: Modifier) {
    val ownerKey = DeploymentOwnerKey(state.owner)
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    val lifecycleState by lifecycle.currentStateAsState()
    val resumed = lifecycleState.isAtLeast(Lifecycle.State.RESUMED)
    val currentApplication = (state.detail as? ApiResult.Success)?.value?.application
    var actionToConfirm by remember(ownerKey, state.selectedId, resumed, currentApplication) {
        mutableStateOf<Pair<DeploymentApplication, DeploymentLifecycleAction>?>(null)
    }
    var deleteConfirmation by remember(ownerKey, state.selectedId, resumed, currentApplication) {
        mutableStateOf<DeploymentApplication?>(null)
    }
    var rollbackRevision by remember(ownerKey, state.selectedId, resumed, currentApplication) {
        mutableStateOf<Pair<DeploymentApplication, DeploymentRevision>?>(null)
    }
    var reinstallConfirmation by remember(ownerKey, state.selectedId, resumed, currentApplication) {
        mutableStateOf<Pair<DeploymentApplication, String>?>(null)
    }
    var updateTemplate by remember(ownerKey, state.selectedId) { mutableStateOf<DeploymentApplication?>(null) }
    var newRevision by remember(ownerKey, state.selectedId) { mutableStateOf<DeploymentSnapshot?>(null) }
    var editDefinition by remember(ownerKey, state.selectedId) { mutableStateOf<DeploymentApplication?>(null) }
    var section by rememberSaveable(ownerKey, state.selectedId) { mutableStateOf("overview") }
    Column(modifier.fillMaxSize()) {
        (state.detail as? ApiResult.Success)?.value?.application?.let { Text(it.name, style = MaterialTheme.typography.titleMedium) }
        WorkspaceNavigation(listOf(WorkspaceDestination("overview", R.string.workspace_overview), WorkspaceDestination("versions", R.string.workspace_versions), WorkspaceDestination("operations", R.string.workspace_operations), WorkspaceDestination("logs", R.string.workspace_logs), WorkspaceDestination("backup", R.string.workspace_backup)), section, { section = it })
        key(ownerKey, state.selectedId) {
            listOf("overview", "versions", "operations", "logs", "backup").forEach { pane ->
                key(pane) {
                    WorkspaceSection(section == pane, Modifier.weight(1f)) {
                        if (pane == "backup") {
                            Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                                (state.detail as? ApiResult.Success)?.value?.let { snapshot ->
                                    snapshot.activeOperation?.let { OperationCard(it, stringResource(R.string.deployments_active)) }
                                    state.owner?.let { active ->
                                        androidx.compose.runtime.key(DeploymentOwnerKey(active), snapshot.application.id, state.detailCheckedAtMillis) {
                                            DescriptorTransfer(active, !state.loading && !state.detailLoading && !state.submitting &&
                                                snapshot.activeOperation == null, exportId = snapshot.application.id)
                                        }
                                    }
                                    BackupRecoveryCard(state.owner, snapshot.application.id)
                                }
                            }
                        } else LazyColumn(Modifier.fillMaxSize(), state = androidx.compose.foundation.lazy.rememberLazyListState(), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                            if (state.selectedId == null) item { EmptyHint(stringResource(R.string.deployments_select)) }
                            item { RefreshProgressIndicator(visible = state.detailLoading) }
                            state.detailCheckedAtMillis?.let { item { CheckedAt(it) } }
                            when (val result = state.detail) {
                                is ApiResult.Success -> {
                                    val snapshot = result.value
                                    val app = snapshot.application
                                    if (pane == "overview") item {
                                        SectionCard(title = app.name, subtitle = stringResource(R.string.deployments_overview)) {
                                            Text(stringResource(R.string.deployments_actual, label(app.actualState)))
                                            Text(stringResource(R.string.deployments_desired, label(app.desiredState)))
                                            Text(stringResource(R.string.deployments_revision, revisionLabel(app.currentRevisionNumber)))
                                            if (app.catalogTemplateId != null && app.catalogTemplateVersion != null) {
                                                Text(stringResource(R.string.catalog_instance_version, app.catalogTemplateId, app.catalogTemplateVersion))
                                            }
                                            Text(stringResource(R.string.deployments_source, label(app.sourceKind)))
                                            Text(stringResource(R.string.deployments_workload, label(app.workloadKind)))
                                            Text(stringResource(R.string.deployments_readiness, label(app.readinessLevel)))
                                            app.containerName?.let { Text(stringResource(R.string.deployments_container, it)) }
                                            Text(stringResource(R.string.deployments_ports,
                                            app.hostPort?.let { "${app.bindAddress}:$it" } ?: stringResource(R.string.deployments_unpublished), app.containerPort))
                                            app.domain?.let { Text(stringResource(R.string.deployments_domain, it)) }
                                            state.owner?.let { owner -> DeploymentServiceAccess(owner, app) {
                                                    browser.state.value.owner === owner && (browser.state.value.detail as? ApiResult.Success)?.value?.application == app
                                                } }
                                            if (app.driftProblemCode != null) Text(stringResource(R.string.deployments_drift), color = MaterialTheme.colorScheme.error)
                                            val retained = app.desiredState == "retained"
                                            if (!retained) Row(horizontalArrangement = Arrangement.spacedBy(Spacing.sm)) {
                                                if (app.actualState == "running") {
                                                    TextButton(onClick = { actionToConfirm = app to DeploymentLifecycleAction.Stop }, enabled = !state.submitting && !state.controlBlocked) {
                                                        Text(stringResource(R.string.deployment_stop))
                                                    }
                                                    TextButton(onClick = { actionToConfirm = app to DeploymentLifecycleAction.Restart }, enabled = !state.submitting && !state.controlBlocked) {
                                                        Text(stringResource(R.string.deployment_restart))
                                                    }
                                                } else if (app.actualState == "stopped") {
                                                    TextButton(onClick = { browser.lifecycle(app, DeploymentLifecycleAction.Start) }, enabled = !state.submitting && !state.controlBlocked) {
                                                        Text(stringResource(R.string.deployment_start))
                                                    }
                                                }
                                            }
                                            val retainedRevision = snapshot.revisions.singleOrNull { it.isCurrent }
                                            if (retained && app.catalogTemplateId != null && retainedRevision != null) {
                                                TextButton(
                                                    onClick = { reinstallConfirmation = app to retainedRevision.id },
                                                    enabled = !state.submitting && !state.controlBlocked && snapshot.activeOperation == null,
                                                ) { Text(stringResource(R.string.catalog_reinstall)) }
                                                state.owner?.let { owner ->
                                                    RetainedRemoval(browser, owner, app, retainedRevision.id,
                                                        !state.submitting && !state.controlBlocked && snapshot.activeOperation == null
                                                            && state.pendingRemoval == null && section == "overview")
                                                }
                                            }
                                            if (!retained) TextButton(onClick = { deleteConfirmation = app }, enabled = resumed && !state.submitting && !state.controlBlocked && snapshot.activeOperation == null) {
                                                Text(stringResource(R.string.deployment_delete), color = MaterialTheme.colorScheme.error)
                                            }
                                            if (!retained && app.catalogTemplateId != null && app.currentRevisionNumber != null) TextButton(onClick = { updateTemplate = app }, enabled = !state.submitting && !state.controlBlocked && snapshot.activeOperation == null && state.catalog is ApiResult.Success) {
                                                Text(stringResource(R.string.catalog_update_title))
                                            }
                                            if (app.catalogTemplateId == null) TextButton(onClick = { viewModel.clearStagedArchive(); newRevision = snapshot }, enabled = !state.submitting && !state.controlBlocked && snapshot.activeOperation == null &&
                                            (state.runtime as? ApiResult.Success)?.value?.isAvailable == true) {
                                                Text(stringResource(R.string.deployments_new_revision))
                                            }
                                            if (!retained) TextButton(onClick = { editDefinition = app }, enabled = !state.submitting && !state.controlBlocked && snapshot.activeOperation == null) {
                                                Text(stringResource(R.string.deployments_edit_definition))
                                            }
                                        }
                                    }
                                    snapshot.activeOperation?.let { operation ->
                                        item { OperationCard(operation, stringResource(R.string.deployments_active), if (operation.cancellable && !state.submitting && !state.controlBlocked) ({ browser.cancel(operation) }) else null) }
                                    }
                                    if (pane == "logs") {
                                        item { DeploymentLogsContent(state, { browser.loadLogs() }, browser::loadMoreLogs, browser::retryLogs) }
                                    }
                                    if (pane == "versions") {
                                        item { Text(stringResource(R.string.deployments_revisions), style = MaterialTheme.typography.titleMedium) }
                                        if (snapshot.revisions.isEmpty()) item { EmptyHint(stringResource(R.string.deployments_no_revisions)) }
                                        items(snapshot.revisions, key = { it.id }) { revision ->
                                            SectionCard(title = stringResource(R.string.deployments_revision_number, revision.number)) {
                                                Text(revision.imageReference, style = MaterialTheme.typography.bodySmall)
                                                revision.catalogTemplateId?.let { Text(stringResource(R.string.catalog_instance_version, it, revision.catalogTemplateVersion.orEmpty()), style = MaterialTheme.typography.bodySmall) }
                                                if (revision.isCurrent) {
                                                    Text(stringResource(R.string.deployments_current), color = MaterialTheme.colorScheme.primary)
                                                } else if (snapshot.application.catalogTemplateId == null) {
                                                    TextButton(onClick = { rollbackRevision = app to revision }, enabled = !state.submitting && !state.controlBlocked && snapshot.activeOperation == null) {
                                                        Text(stringResource(R.string.deployment_rollback))
                                                    }
                                                }
                                            }
                                        }
                                    }
                                    if (pane == "operations") {
                                        item { Text(stringResource(R.string.deployments_operations), style = MaterialTheme.typography.titleMedium) }
                                        if (snapshot.operations.isEmpty()) item { EmptyHint(stringResource(R.string.deployments_no_operations)) }
                                        items(snapshot.operations.filter { it.operationId != snapshot.activeOperation?.operationId }, key = { it.operationId }) {
                                            OperationCard(it, label(it.kind))
                                        }
                                    }
                                }
                                null -> Unit
                                else -> item { OperationMessageDialog(result.deploymentFailure().text(), eventKey = result) }
                            }
                        }
                    }
                }
            }
        }
    }
    updateTemplate?.let { application -> state.owner?.let { owner ->
        CatalogUpdateDialog(owner, application, (state.catalog as? ApiResult.Success)?.value.orEmpty(), (state.runtime as? ApiResult.Success)?.value,
            onDismiss = { updateTemplate = null }, onAccepted = browser::revisionAccepted)
    } }
    newRevision?.let { snapshot ->
        state.owner?.let { owner -> DeploymentRevisionDialog(owner, snapshot,
            (state.templates as? ApiResult.Success)?.value?.firstOrNull { it.sourceKind == snapshot.application.sourceKind },
            state.stagedArchive, state.archiveStaging, viewModel::stageArchive, viewModel::stageServerArchive, viewModel::clearStagedArchive,
            onDismiss = { viewModel.clearStagedArchive(); newRevision = null }, onAccepted = browser::revisionAccepted) }
    }
    editDefinition?.let { application ->
        state.owner?.let { owner -> DeploymentDefinitionDialog(owner, application, onDismiss = { editDefinition = null }, onSaved = browser::refresh) }
    }
    actionToConfirm?.let { (reviewed, action) ->
        AlertDialog(
            onDismissRequest = { if (!state.submitting) actionToConfirm = null },
            title = { Text(stringResource(R.string.deployments_confirm_title)) },
            text = { Text(stringResource(R.string.deployments_confirm_action, label(action.name))) },
            confirmButton = {
                TextButton(onClick = { browser.lifecycle(reviewed, action); actionToConfirm = null }, enabled = !state.submitting && !state.controlBlocked) {
                    Text(stringResource(R.string.deployments_confirm))
                }
            },
            dismissButton = { TextButton(onClick = { actionToConfirm = null }, enabled = !state.submitting) { Text(stringResource(R.string.common_cancel)) } },
        )
    }
    rollbackRevision?.let { (reviewed, revision) ->
        AlertDialog(
            onDismissRequest = { if (!state.submitting) rollbackRevision = null },
            title = { Text(stringResource(R.string.deployments_rollback_title)) },
            text = { Text(stringResource(R.string.deployments_rollback_note, revision.number)) },
            confirmButton = {
                TextButton(onClick = { browser.rollback(reviewed, revision); rollbackRevision = null }, enabled = !state.submitting && !state.controlBlocked) {
                    Text(stringResource(R.string.deployment_rollback))
                }
            },
            dismissButton = { TextButton(onClick = { rollbackRevision = null }, enabled = !state.submitting) { Text(stringResource(R.string.common_cancel)) } },
        )
    }
    val reinstallOwner = state.owner
    if (resumed && reinstallOwner != null) reinstallConfirmation?.let { (reviewed, revisionId) ->
        AlertDialog(
            onDismissRequest = { reinstallConfirmation = null },
            title = { Text(stringResource(R.string.catalog_reinstall)) },
            text = { Text(stringResource(R.string.catalog_reinstall_confirm, revisionId)) },
            confirmButton = {
                TextButton(onClick = {
                    reinstallConfirmation = null
                    if (lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED))
                        browser.reinstallCatalog(reinstallOwner, reviewed, revisionId)
                }, enabled = !state.submitting && !state.controlBlocked) { Text(stringResource(R.string.deployments_confirm)) }
            },
            dismissButton = { TextButton(onClick = { reinstallConfirmation = null }) { Text(stringResource(R.string.common_cancel)) } },
        )
    }
    deleteConfirmation?.let { reviewed ->
        AlertDialog(
            onDismissRequest = { if (!state.submitting) deleteConfirmation = null },
            title = { Text(stringResource(R.string.deployments_delete_title)) },
            text = { Text(stringResource(R.string.deployments_delete_note)) },
            confirmButton = {
                TextButton(onClick = { browser.delete(reviewed); deleteConfirmation = null }, enabled = !state.submitting && !state.controlBlocked) {
                    Text(stringResource(R.string.deployment_delete))
                }
            },
            dismissButton = { TextButton(onClick = { deleteConfirmation = null }, enabled = !state.submitting) { Text(stringResource(R.string.common_cancel)) } },
        )
    }
}

/**
 * A recovery capability deliberately starts as a read and preflight surface.  It never keeps an
 * encryption key or a plaintext object on the device, and it does not turn a failed preflight into
 * an unsafe client-side fallback.
 */
@Composable
private fun BackupRecoveryCard(owner: SessionState.Active?, applicationId: String) {
    if (owner == null) return
    if (ServerCapabilities.BACKUP_RECOVERY !in owner.capabilities) {
        EmptyHint(stringResource(R.string.backup_recovery_not_supported))
        return
    }
    val container = appContainer()
    val scope = rememberCoroutineScope()
    val ownerKey = DeploymentOwnerKey(owner)
    val editor = remember(ownerKey, applicationId, scope) { BackupRecoveryEditor(container.session, container.backupRecovery, owner, applicationId, scope) }
    DisposableEffect(editor) { onDispose { editor.close() } }
    BackupRecoveryContent(editor)
}

@Composable
private fun BackupUninstallDialogs(editor: BackupRecoveryEditor, state: BackupRecoveryViewState) {
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle, editor) {
        val observer = androidx.lifecycle.LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) editor.dismissUninstall()
        }
        lifecycle.addObserver(observer)
        onDispose {
            lifecycle.removeObserver(observer)
            editor.dismissUninstall()
        }
    }
    state.uninstallReview?.let { review -> key(review.planId) {
        AlertDialog(
            onDismissRequest = editor::dismissUninstall,
            title = {
                Text(stringResource(R.string.backup_uninstall) + if (state.uninstallReviews.size > 1)
                    "  ${state.reviewIndex + 1}/${state.uninstallReviews.size}" else "")
            },
            text = { Text(stringResource(R.string.backup_uninstall_note, review.backupId, review.verifiedAt, review.length),
                Modifier.verticalScroll(rememberScrollState())) },
            confirmButton = {
                TextButton(onClick = { editor.confirmUninstall(review) }, enabled = editor.canRemove) {
                    Text(stringResource(if (state.reviewIndex == state.uninstallReviews.lastIndex)
                        R.string.backup_uninstall_issue else R.string.backup_uninstall_next))
                }
            },
            dismissButton = { TextButton(onClick = editor::dismissUninstall) { Text(stringResource(R.string.common_cancel)) } },
        )
    } }
    state.grants.takeIf { it.isNotEmpty() && editor.canRemove }?.let { grants ->
        var reveal by remember(grants) { mutableStateOf(false) }
        AlertDialog(
            properties = DialogProperties(securePolicy = SecureFlagPolicy.SecureOn),
            onDismissRequest = editor::dismissUninstall,
            title = { Text(stringResource(R.string.backup_uninstall_code)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    grants.forEachIndexed { index, grant ->
                        Text((if (grants.size > 1) "${index + 1}. " else "") +
                            stringResource(R.string.backup_uninstall_instruction, grant.backupId, grant.expiresAt))
                    }
                    TextButton(onClick = { reveal = !reveal }) {
                        Text(stringResource(if (reveal) R.string.backup_uninstall_hide else R.string.backup_uninstall_show))
                    }
                    if (reveal) Text(grants.joinToString(",") { it.authorizationId }, Modifier.clearAndSetSemantics { }, fontFamily = FontFamily.Monospace)
                }
            },
            confirmButton = { TextButton(onClick = editor::dismissUninstall) { Text(stringResource(R.string.common_close)) } },
        )
    }
}

@Composable
private fun BackupUninstallAction(editor: BackupRecoveryEditor, ids: List<String>, enabled: Boolean) {
    if (ids.isEmpty()) return
    var picking by remember(editor, ids) { mutableStateOf(false) }
    TextButton(enabled = enabled, onClick = {
        if (ids.size == 1) editor.reviewUninstall(ids) else picking = true
    }) { Text(stringResource(R.string.backup_uninstall)) }
    if (!picking || !enabled) return
    var selected by remember { mutableStateOf(emptyList<String>()) }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle) {
        val observer = androidx.lifecycle.LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) picking = false
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }
    AlertDialog(
        onDismissRequest = { picking = false },
        title = { Text(stringResource(R.string.backup_uninstall_pick)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                ids.forEach { id ->
                    val order = selected.indexOf(id)
                    CheckboxOption(order >= 0, if (order >= 0) "${order + 1}. $id" else id,
                        order >= 0 || selected.size < 16) { checked ->
                        selected = if (checked) selected + id else selected - id
                    }
                }
            }
        },
        confirmButton = {
            TextButton(enabled = selected.isNotEmpty(), onClick = {
                picking = false
                editor.reviewUninstall(selected)
            }) { Text(stringResource(R.string.backup_uninstall_review)) }
        },
        dismissButton = { TextButton(onClick = { picking = false }) { Text(stringResource(R.string.common_cancel)) } },
    )
}

@Composable
internal fun BackupRecoveryContent(editor: BackupRecoveryEditor) {
    LaunchedEffect(editor) { editor.load() }
    val state = editor.state
    BackupUninstallDialogs(editor, state)
    state.review?.let { review ->
        AlertDialog(
            onDismissRequest = editor::dismissRemoval,
            title = { Text(stringResource(R.string.backup_remove)) },
            text = { Text(stringResource(R.string.backup_remove_note, review.backupId, review.verifiedAt, review.length)) },
            confirmButton = {
                TextButton(onClick = { editor.confirmRemoval(review) }, enabled = editor.canRemove) {
                    Text(stringResource(R.string.common_delete), color = MaterialTheme.colorScheme.error)
                }
            },
            dismissButton = { TextButton(onClick = editor::dismissRemoval) { Text(stringResource(R.string.common_cancel)) } },
        )
    }
    SectionCard(title = stringResource(R.string.backup_recovery_title), subtitle = stringResource(R.string.backup_recovery_note)) {
        TextButton(onClick = { editor.load() }, enabled = !state.loading && !state.creating && !state.removing) {
            Text(stringResource(R.string.common_refresh))
        }
        RefreshProgressIndicator(visible = state.loading || state.removing)
        state.handoff?.let {
            Text(stringResource(when (it) {
                BackupHandoffResult.Failed -> R.string.backup_uninstall_failed
                BackupHandoffResult.Uncertain -> R.string.backup_uninstall_uncertain
                BackupHandoffResult.Revoked -> R.string.backup_uninstall_revoked
            }))
        }
        state.removalResult?.let { result ->
            val message = when {
                result is ApiResult.Success && result.value.cleanupPending -> R.string.backup_remove_pending
                result is ApiResult.Success -> R.string.backup_removed
                state.lookup != null -> R.string.backup_remove_unknown
                else -> R.string.backup_remove_failed
            }
            Text(stringResource(message))
        }
        if (state.lookup != null && editor.canRemove)
            TextButton(onClick = editor::refreshReceipt, enabled = !state.removing && !state.loading && !state.creating) {
                Text(stringResource(R.string.backup_remove_check))
            }
        when (val manifests = state.manifests) {
            is ApiResult.Success -> {
                if (manifests.value.isEmpty()) Text(stringResource(R.string.backup_recovery_empty))
                if (editor.canRemove) {
                    BackupUninstallAction(editor, manifests.value.filter { it.state.equals("verified", true) }.map { it.backupId },
                        state.lookup == null && !state.loading && !state.creating && !state.removing)
                }
                manifests.value.forEach { manifest ->
                    HorizontalDivider()
                    Text(stringResource(R.string.backup_recovery_item, manifest.backupId.take(8), manifest.state))
                    if (manifest.objects.isNotEmpty()) Text(stringResource(R.string.backup_recovery_objects, manifest.objects.size))
                    if (editor.canRemove && manifest.state.equals("verified", true)) {
                        TextButton(onClick = { editor.reviewRemoval(manifest.backupId) },
                            enabled = state.lookup == null && !state.loading && !state.creating && !state.removing) {
                            Text(stringResource(R.string.backup_remove), color = MaterialTheme.colorScheme.error)
                        }
                    }
                    manifest.problemCode?.let { Text(it, color = MaterialTheme.colorScheme.error) }
                    TextButton(onClick = {
                        editor.select(manifest.backupId)
                    }, enabled = !state.loading && !state.creating && !state.removing) { Text(stringResource(R.string.backup_recovery_preflight)) }
                }
            }
            null -> Unit
            else -> Text(stringResource(R.string.backup_recovery_unavailable), color = MaterialTheme.colorScheme.error)
        }
        OutlinedButton(onClick = { editor.create() }, enabled = !state.loading && !state.creating && !state.removing) {
            Text(stringResource(if (state.pendingRequest) R.string.backup_recovery_retry_create else R.string.backup_recovery_create))
        }
        RefreshProgressIndicator(visible = state.creating)
        if (state.reconciliation is ApiResult.Problem || state.reconciliation is ApiResult.Transport)
            Text(stringResource(R.string.backup_recovery_reconcile_failed), color = MaterialTheme.colorScheme.error)
        if (state.pendingRequest) Text(stringResource(R.string.backup_recovery_request_unknown), color = MaterialTheme.colorScheme.onSurfaceVariant)
        when (state.creation) {
            is ApiResult.Success -> Text(stringResource(R.string.backup_recovery_created))
            null -> Unit
            else -> OperationMessageDialog(stringResource(R.string.backup_recovery_create_failed), eventKey = editor.creationFeedbackVersion)
        }
        val selected = state.selectedBackupId
        if (selected != null && state.preflight == null) {
            WaitingBar(Modifier.fillMaxWidth())
        }
        when (val preflight = state.preflight) {
            is ApiResult.Success -> {
                if (preflight.value.canRestore) Text(stringResource(R.string.backup_recovery_ready_new_instance), color = MaterialTheme.colorScheme.primary)
                else OperationMessageDialog((listOf(stringResource(R.string.backup_recovery_blocked)) + preflight.value.blockers).joinToString("\n"), eventKey = editor.preflightFeedbackVersion, tone = StatusTone.Warning)
            }
            null -> Unit
            else -> OperationMessageDialog(stringResource(R.string.backup_recovery_preflight_failed), eventKey = editor.preflightFeedbackVersion)
        }
    }
}

@Composable
private fun OperationCard(operation: DeploymentOperation, title: String, onCancel: (() -> Unit)? = null) {
    SectionCard(title = title) {
        ExecutionStatusChip(stringResource(R.string.deployments_operation_state, label(operation.state)), operation.state)
        Text(stringResource(R.string.deployments_stage, label(operation.stage)))
        Text(stringResource(R.string.deployments_operation_id, operation.operationId), style = MaterialTheme.typography.bodySmall)
        operation.problemCode?.let { Text(deploymentProblem(it).text(), color = MaterialTheme.colorScheme.error) }
        operation.recoveryProblemCode?.let { code ->
            val message = deploymentRecoveryLabel(code)
            Text(stringResource(message), color = if (message == R.string.deployments_restored)
                MaterialTheme.colorScheme.onSurface else MaterialTheme.colorScheme.error)
        }
        onCancel?.let { TextButton(onClick = it) { Text(stringResource(R.string.common_cancel)) } }
    }
}

@Composable
private fun label(value: String): String = stringResource(deploymentLabel(value))

@Composable
private fun revisionLabel(number: Int?): String = number?.toString() ?: stringResource(R.string.deployments_no_revision)

@Composable
internal fun catalogBlockerText(blocker: CatalogInstallBlocker): String = stringResource(
    when (blocker) {
        CatalogInstallBlocker.UnsupportedSchema -> R.string.catalog_blocked_schema
        CatalogInstallBlocker.UntrustedSource -> R.string.catalog_blocked_trust
        CatalogInstallBlocker.Withdrawn -> R.string.catalog_blocked_withdrawn
        CatalogInstallBlocker.MissingCapability -> R.string.catalog_blocked_capability
        CatalogInstallBlocker.RuntimeUnavailable -> R.string.catalog_blocked_runtime
        CatalogInstallBlocker.UnsupportedPlatform -> R.string.catalog_blocked_platform
        CatalogInstallBlocker.InvalidField -> R.string.catalog_blocked_field
    },
)


/** Drafts and confirmations belong to one login instance, even when its visible account fields match. */
internal class DeploymentOwnerKey(private val owner: SessionState.Active?) {
    override fun equals(other: Any?): Boolean = other is DeploymentOwnerKey && owner === other.owner
    override fun hashCode(): Int = System.identityHashCode(owner)
}

@Composable
private fun CheckedAt(millis: Long) {
    Text(stringResource(R.string.deployments_checked_at, DateFormat.getDateTimeInstance(DateFormat.SHORT, DateFormat.MEDIUM).format(Date(millis))),
        style = MaterialTheme.typography.bodySmall)
}
