package app.relaxkonos.mobile.ui.manage.docker

import androidx.compose.runtime.saveable.rememberSaveable
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.theme.Spacing
import java.util.UUID

private class ResourceLeaveReview(val editor: Any, val draft: DockerResourceDraft, val action: () -> Unit)

@Composable internal fun dockerResourceViewModel(key: String): DockerResourceViewModel {
    val container = appContainer()
    return viewModel(key = key, factory = viewModelFactory {
        initializer { DockerResourceViewModel(container.session, container.dockerResources, container.dockerMutationGate) }
    })
}
@Composable fun DockerResourceScreen(onBack: () -> Unit, onOpenControl: () -> Unit, onOpenCompose: (String) -> Unit,
    onOpenApplication: (String) -> Unit, modifier: Modifier = Modifier, resourceKind: DockerResourceKind? = null, active: Boolean = true) {
    val model = dockerResourceViewModel(key = "docker-resources-${resourceKind?.name ?: "all"}")
    DockerResourceContent(model, appContainer().activeSession, onBack, onOpenControl, onOpenCompose, onOpenApplication, modifier, resourceKind, active)
}
@OptIn(ExperimentalLayoutApi::class)
@Composable internal fun DockerResourceContent(model: DockerResourceViewModel, owner: SessionState.Active?,
    onBack: () -> Unit, onOpenControl: () -> Unit, onOpenCompose: (String) -> Unit, onOpenApplication: (String) -> Unit,
    modifier: Modifier = Modifier, resourceKind: DockerResourceKind? = null, active: Boolean = true) {
    val state = model.state
    val visible = owner === state.owner; val facts = state.facts.takeIf { visible }; val target = state.target.takeIf { visible }
    val ready = visible && owner?.privilegedOperations == true && !state.busy && state.blocked == null && state.pending.isEmpty() && facts?.status?.available == true
    var kind by remember(owner) { mutableStateOf(resourceKind ?: DockerResourceKind.Containers) }
    var draft by remember(owner) { mutableStateOf<DockerResourceDraft?>(null) }
    var draftEditor by remember(owner) { mutableStateOf(Any()) }
    val confirmation = model.confirmation?.takeIf { it.owner === owner }
    var leave by remember(owner) { mutableStateOf<ResourceLeaveReview?>(null) }
    var reveal by remember(owner, target?.id) { mutableStateOf(false) }
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    var lifecycleEpoch by remember(owner, lifecycle) { mutableIntStateOf(0) }
    val observationEpoch = lifecycleEpoch
    val currentActive = rememberUpdatedState(active)
    val currentOwner = rememberUpdatedState(owner)
    val currentInteraction = { currentActive.value && currentOwner.value === owner && model.state.owner === owner &&
        lifecycleEpoch == observationEpoch && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED) }
    DisposableEffect(owner, target?.id, lifecycle, active) {
        fun withdraw() { model.withdrawReview(owner); leave = null; reveal = false }
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE) { withdraw(); lifecycleEpoch++ }
            if (event == Lifecycle.Event.ON_RESUME) lifecycleEpoch++
        }
        lifecycle.addObserver(observer)
        if (!active) { withdraw(); lifecycleEpoch++ }
        onDispose { lifecycle.removeObserver(observer) }
    }
    val observedDraft = draft
    val observedEditor = draftEditor
    val navigate: (() -> Unit) -> Unit = { action ->
        if (currentInteraction() && !model.state.busy && leave == null && draft === observedDraft && draftEditor === observedEditor) {
            if (observedDraft != null) leave = ResourceLeaveReview(observedEditor, observedDraft, action) else action()
        }
    }
    fun openEditor(value: DockerResourceDraft) {
        if (currentInteraction() && ready && !model.state.busy && model.state.facts === facts &&
            draftEditor === observedEditor && draft == null && leave == null && model.confirmation == null) {
            draftEditor = Any(); draft = value
        }
    }
    fun confirm(change: DockerResourceChange) {
        if (currentInteraction() && ready && !model.state.busy && leave == null && model.state.facts === facts)
            facts?.let { model.requestChange(requireNotNull(owner), it, target.takeIf { change.target != null }, change) }
    }
    LaunchedEffect(owner, state.owner) { if (visible && owner != null) model.refresh() }
    LaunchedEffect(owner, state.saved) { if (visible && state.saved > 0) draft = null }
    LaunchedEffect(active, owner, observationEpoch, target?.id, target?.container?.state, state.busy, draft, confirmation) {
        if (active && visible && draft == null && confirmation == null) model.observeStats {
            active && lifecycleEpoch == observationEpoch && lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED) && draft == null && model.confirmation == null
        }
    }
    DisposableEffect(owner) { onDispose { model.stop() } }
    BackHandler(active && draft != null) { navigate { draft = null } }
    Column(modifier.fillMaxSize().imePadding().verticalScroll(rememberScrollState()).padding(Spacing.lg), verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
        ScreenHeader(stringResource(R.string.docker_resources_title), onBack = { navigate(onBack) })
        if (owner?.capabilities?.contains(ServerCapabilities.DOCKER) != true) { Text(stringResource(R.string.error_capability_missing)); return@Column }
        PageActionRow(refresh = {
            TextButton(enabled = !state.busy, onClick = { navigate { draft = null; model.refresh() } }) { ActionLabel(R.string.common_refresh) }
        })
        RefreshProgressIndicator(visible = visible && state.busy)
        if (active) OperationMessageDialog(state.problem?.takeIf { visible && !state.busy }?.let { controlProblem(it) },
            eventKey = owner to state.feedbackVersion)
        if (active && visible && owner.privilegedOperations && draft == null && confirmation == null)
            DockerResolutionActions(model, state, currentInteraction)
        if (visible && state.blocked != null) Text(controlProblem(state.blocked), color = MaterialTheme.colorScheme.error)
        if (visible && (state.pending.isNotEmpty() || state.result != null)) TextButton(onClick = { navigate(onOpenControl) }) { Text(stringResource(R.string.workspace_records)) }
        if (facts == null) Text(stringResource(R.string.docker_control_unverified))
        else if (!facts.status.available) { Text(stringResource(R.string.docker_control_unavailable)); Text(controlProblem(facts.status.problemCode)) }
        else {
            if (resourceKind == null) FlowRow { DockerResourceKind.entries.forEach { item -> FilterChip(selected = kind == item, enabled = !state.busy,
                onClick = { navigate { draft = null; kind = item; model.refresh() } }, label = { Text(resourceKindLabel(item)) }) } }
            val create = when (kind) { DockerResourceKind.Containers -> DockerResourceAction.CreateContainer; DockerResourceKind.Images -> DockerResourceAction.PullImage; DockerResourceKind.Networks -> DockerResourceAction.CreateNetwork; DockerResourceKind.Volumes -> DockerResourceAction.CreateVolume }
            key(observationEpoch, draftEditor) {
                if (owner.privilegedOperations) OutlinedButton(enabled = ready && draft == null, onClick = { openEditor(DockerResourceDraft(create, driver = if (kind == DockerResourceKind.Networks) "bridge" else "local")) }) { Text(resourceActionLabel(create)) }
            }
            if (kind == DockerResourceKind.Images && active && ready && draft == null && confirmation == null) {
                key(owner, state.feedbackVersion, draftEditor) { DockerArchiveActions(model, state) }
            }
            val rows = when (kind) {
                DockerResourceKind.Containers -> facts.containers.orEmpty().map { Triple(it.id, it.names, "${it.image} · ${dockerContainerStatus(it.state, it.status)}") }
                DockerResourceKind.Images -> facts.images.orEmpty().map { Triple(it.id, "${it.repository}:${it.tag}", "${it.id} · ${it.size} · ${it.createdSince}") }
                DockerResourceKind.Networks -> facts.networks.orEmpty().map { Triple(it.id, it.name, "${it.driver} · ${it.scope}") }
                DockerResourceKind.Volumes -> facts.volumes.orEmpty().map { Triple(it.name, it.name, "${it.driver} · ${it.mountpoint}") }
            }
            @Composable fun listing() { SectionCard(resourceKindLabel(kind)) {
                if (rows.isEmpty()) Text(stringResource(R.string.docker_empty_resources))
                rows.forEach { (id, name, subtitle) -> ListRow(name, subtitle = subtitle, onClick = { navigate { draft = null; reveal = false; model.select(kind, id) } }) }
            } }
            @Composable fun detail() {
                target?.takeIf { it.kind == kind }?.let { selected -> SectionCard(stringResource(R.string.docker_resources_detail)) {
                    Text(selected.id)
                    selected.container?.let { c ->
                        Text("${c.name} · ${c.image}"); Text(dockerContainerStatus(c.state, c.status)); Text(c.created)
                        Text(c.ports.joinToString("\n")); Text(c.mounts.joinToString("\n")); Text(c.networks.joinToString("\n")); Text(c.restartPolicy)
                        if (reveal) { Text(c.command); Text(c.workingDirectory); Text(c.environment.joinToString("\n")) }
                        state.stats?.let { Text(stringResource(R.string.docker_resources_stats, it.cpuPercent, it.memoryUsage, it.networkIo, it.blockIo)) }
                        TextButton(enabled = !state.busy, onClick = model::logs) { Text(stringResource(R.string.docker_service_logs)) }
                        if (reveal) state.logs?.let { Text(it.lines.joinToString("\n")); if (it.truncated) Text(stringResource(R.string.docker_resources_truncated)) }
                    }
                    selected.network?.let { Text("${it.name} · ${it.driver} · ${it.scope}"); Text(stringResource(R.string.docker_resources_references, it.containers.joinToString(", "))) }
                    selected.volume?.let { Text("${it.name} · ${it.driver}"); Text(it.mountpoint); Text(stringResource(R.string.docker_resources_references, it.usedBy.joinToString(", "))); Text(stringResource(R.string.docker_resources_volume_warning)) }
                    TextButton(onClick = { reveal = !reveal }) { Text(stringResource(if (reveal) R.string.docker_resources_hide_sensitive else R.string.docker_resources_show_sensitive)) }
                    if (reveal) selected.labels.forEach { (k, v) -> Text("$k=$v") }
                    if (selected.managed) {
                        Text(stringResource(R.string.docker_resources_managed))
                        selected.stack?.let { stack -> TextButton(onClick = { navigate { onOpenCompose(stack) } }) { Text(stringResource(R.string.docker_stacks)) } }
                        selected.applicationId?.takeIf { ServerCapabilities.APPLICATION_DEPLOYMENTS in owner.capabilities && runCatching { UUID.fromString(it) }.isSuccess }?.let { id ->
                            TextButton(onClick = { navigate { onOpenApplication(id) } }) { Text(stringResource(R.string.docker_resources_application)) }
                        }
                    } else if (owner.privilegedOperations) FlowRow {
                        if (kind == DockerResourceKind.Containers) {
                            key(observationEpoch, draftEditor) {
                                TextButton(enabled = ready && draft == null, onClick = { openEditor(DockerResourceDraft(DockerResourceAction.RenameContainer, name = selected.container!!.name)) }) { Text(resourceActionLabel(DockerResourceAction.RenameContainer)) }
                            }
                            listOf(DockerResourceAction.Start, DockerResourceAction.Stop, DockerResourceAction.Restart, DockerResourceAction.Pause, DockerResourceAction.Unpause, DockerResourceAction.DeleteContainer).forEach { action ->
                                TextButton(enabled = ready && draft == null && when (action) {
                                    DockerResourceAction.Start -> selected.container?.state in setOf("created", "exited")
                                    DockerResourceAction.DeleteContainer -> selected.container?.state in setOf("created", "exited", "running")
                                    DockerResourceAction.Unpause -> selected.container?.state == "paused"
                                    else -> selected.container?.state == "running"
                                }, onClick = { confirm(DockerResourceChange(action, selected.id)) }) { Text(resourceActionLabel(action)) }
                            }
                        } else {
                            val action = when (kind) { DockerResourceKind.Images -> DockerResourceAction.DeleteImage; DockerResourceKind.Networks -> DockerResourceAction.DeleteNetwork; else -> DockerResourceAction.DeleteVolume }
                            val deletable = selected.network?.let { it.id == selected.id && DockerResourceValidation.removable(it) } ?: selected.volume?.usedBy?.isEmpty() ?: true
                            val reference = if (kind == DockerResourceKind.Images)
                                facts.images?.singleOrNull { it.id == selected.id }?.let { "${it.repository}:${it.tag}" } else null
                            val request = DockerResourceChange(action, selected.id, value = reference, driver = selected.volume?.driver)
                            val allowed = kind != DockerResourceKind.Images || DockerResourceValidation.imageRemoval(request)
                            TextButton(enabled = ready && draft == null && deletable && allowed, onClick = { confirm(request) }) { Text(resourceActionLabel(action)) }
                        }
                    }
                } }
                draft?.let { editing ->
                    val editor = draftEditor
                    val currentEditor = { currentInteraction() && draftEditor === editor && draft === editing &&
                        !model.state.busy && leave == null && model.confirmation == null }
                    key(editor, observationEpoch) {
                        ResourceEditor(editing, { if (currentEditor()) draft = it }, enabled = !state.busy,
                            onCancel = { if (currentEditor()) navigate { draft = null } },
                            onReview = { if (currentEditor()) editing.change(target?.id)?.let(::confirm) }, ready = ready)
                    }
                }
            }
            BoxWithConstraints {
                if (maxWidth >= 600.dp) Row(horizontalArrangement = Arrangement.spacedBy(Spacing.md)) { Column(Modifier.weight(1f)) { listing() }; Column(Modifier.weight(1f)) { detail() } }
                else Column(verticalArrangement = Arrangement.spacedBy(Spacing.md)) { listing(); detail() }
            }
        }
    }
    if (active) confirmation?.let { frozen ->
        val change = frozen.change
        val label = resourceActionLabel(change.action)
        val dismiss = { model.dismissConfirmation(frozen) }
        AlertDialog(
            onDismissRequest = dismiss,
            title = { Text(label) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    val name = frozen.target?.container?.name ?: frozen.target?.network?.name ?: (change.review as? DockerImageRemovalReview)?.reference
                    Text(name ?: change.build?.reference ?: change.archive?.imageId ?: change.container?.name ?: change.target ?: change.value.orEmpty(),
                        style = MaterialTheme.typography.titleMedium)
                    change.review?.let { review ->
                        Text(stringResource(R.string.docker_resources_revision, review.revision.take(12), review.operationId),
                            style = MaterialTheme.typography.bodySmall)
                    }
                    (change.review as? DockerBuildReview)?.let { proof ->
                        Text(stringResource(R.string.docker_build_review, proof.fileCount,
                            proof.stageBases.mapIndexed { index, basis -> "[$index] $basis" }.joinToString("\n"),
                            java.text.DateFormat.getDateTimeInstance().format(java.util.Date(proof.expiresAt * 1000))))
                        if (proof.runsCommands) Text(stringResource(R.string.docker_build_run))
                    }
                    (change.review as? DockerImportReview)?.let { proof ->
                        Text(stringResource(R.string.docker_archive_review, proof.layerCount, proof.archiveDigest,
                            java.text.DateFormat.getDateTimeInstance().format(java.util.Date(proof.expiresAt * 1000))))
                    }
                    if (change.action == DockerResourceAction.RenameContainer)
                        Text(stringResource(R.string.docker_resources_new_name, change.value.orEmpty()))
                    if (name != null && change.target != null && name != change.target)
                        Text(change.target, style = MaterialTheme.typography.bodySmall)
                    change.container?.let {
                        Text(it.image)
                        (change.review as? DockerContainerCreationReview)?.let { proof ->
                            Text(proof.imageId, style = MaterialTheme.typography.bodySmall)
                            Text(stringResource(R.string.docker_resources_network) + " · " + proof.networkId)
                        }
                        if (it.ports.isNotEmpty()) Text(it.ports.joinToString("\n"))
                        if (it.mounts.isNotEmpty()) Text(it.mounts.joinToString("\n"))
                        Text(stringResource(R.string.docker_resources_create_only))
                    }
                    change.driver?.takeIf { it.isNotBlank() }?.let {
                        Text(stringResource(R.string.docker_resources_driver) + " · " + it)
                        if (change.volumeAction != null && it != "local") Text(stringResource(R.string.docker_volume_plugin_warning))
                    }
                    when (change.action) {
                        DockerResourceAction.DeleteContainer -> Text(stringResource(R.string.docker_resources_container_warning))
                        DockerResourceAction.DeleteImage -> Text(stringResource(R.string.docker_resources_image_warning))
                        DockerResourceAction.DeleteVolume -> Text(stringResource(R.string.docker_resources_volume_warning))
                        else -> Unit
                    }
                    if (change.action == DockerResourceAction.DeleteContainer || change.action == DockerResourceAction.Stop) {
                        val force = if (change.action == DockerResourceAction.Stop) R.string.docker_resources_force_stop
                            else R.string.docker_resources_force
                        CheckboxOption(change.force, stringResource(force), !state.busy) { model.updateForce(frozen, it) }
                    }
                    Text(stringResource(R.string.docker_resources_confirm, stringResource(R.string.workspace_records)),
                        style = MaterialTheme.typography.bodySmall)
                }
            },
            confirmButton = { Button(enabled = !state.busy && change.review != null, onClick = { model.change(frozen) }) { Text(label) } },
            dismissButton = { TextButton(onClick = dismiss) { Text(stringResource(R.string.common_cancel)) } }
        )
    }
    if (active) leave?.let { review -> key(review) {
        val currentDecision = { currentInteraction() && !model.state.busy && leave === review &&
            draftEditor === review.editor && draft === review.draft }
        val continueEditing = { if (currentDecision()) leave = null }
        AlertDialog(onDismissRequest = continueEditing, title = { Text(stringResource(R.string.docker_resources_discard)) },
            confirmButton = { Button(onClick = {
                if (currentDecision()) { leave = null; draft = null; model.withdrawReview(owner); review.action() }
            }) { Text(stringResource(R.string.docker_resources_discard)) } },
            dismissButton = { TextButton(onClick = continueEditing) { Text(stringResource(R.string.common_cancel)) } })
    } }
}
@Composable private fun ResourceEditor(draft: DockerResourceDraft, update: (DockerResourceDraft) -> Unit, enabled: Boolean, ready: Boolean, onCancel: () -> Unit, onReview: () -> Unit) = SectionCard(resourceActionLabel(draft.action)) {
    @Composable fun field(label: Int, value: String, change: (String) -> DockerResourceDraft, multi: Boolean = false) {
        OutlinedTextField(value, onValueChange = { update(change(it)) }, label = { Text(stringResource(label)) }, enabled = enabled, singleLine = !multi, modifier = Modifier.fillMaxWidth())
    }
    if (draft.action != DockerResourceAction.PullImage) field(R.string.docker_resources_name, draft.name, { draft.copy(name = it) })
    if (draft.action in listOf(DockerResourceAction.CreateContainer, DockerResourceAction.PullImage)) field(R.string.docker_resources_image, draft.image, { draft.copy(image = it) })
    if (draft.action == DockerResourceAction.CreateContainer) {
        Text(stringResource(R.string.docker_resources_lines))
        field(R.string.docker_resources_arguments, draft.arguments, { draft.copy(arguments = it) }, true)
        field(R.string.docker_resources_ports, draft.ports, { draft.copy(ports = it) }, true)
        field(R.string.docker_resources_environment, draft.environment, { draft.copy(environment = it) }, true)
        field(R.string.docker_resources_mounts, draft.mounts, { draft.copy(mounts = it) }, true)
        field(R.string.docker_resources_network, draft.network, { draft.copy(network = it) })
        field(R.string.docker_resources_restart, draft.restart, { draft.copy(restart = it) })
        field(R.string.docker_resources_cpu, draft.cpu, { draft.copy(cpu = it) })
        field(R.string.docker_resources_memory, draft.memory, { draft.copy(memory = it) })
        field(R.string.docker_resources_pids, draft.pids, { draft.copy(pids = it) })
        field(R.string.docker_resources_log_driver, draft.logDriver, { draft.copy(logDriver = it) })
        field(R.string.docker_resources_log_options, draft.logOptions, { draft.copy(logOptions = it) }, true)
    }
    if (draft.action == DockerResourceAction.CreateNetwork || draft.action == DockerResourceAction.CreateVolume)
        field(R.string.docker_resources_driver, draft.driver, { draft.copy(driver = it) })
    if (draft.action in listOf(DockerResourceAction.CreateContainer, DockerResourceAction.CreateVolume)) field(R.string.docker_resources_labels, draft.labels, { draft.copy(labels = it) }, true)
    key(draft) {
        Row { TextButton(enabled = enabled, onClick = onCancel) { Text(stringResource(R.string.common_cancel)) }; Button(enabled = ready && draft.change(null) != null, onClick = onReview) { Text(stringResource(R.string.docker_resources_review)) } }
    }
}
@Composable internal fun resourceKindLabel(kind: DockerResourceKind): String = stringResource(when (kind) {
    DockerResourceKind.Containers -> R.string.docker_containers; DockerResourceKind.Images -> R.string.docker_images; DockerResourceKind.Networks -> R.string.docker_networks; DockerResourceKind.Volumes -> R.string.docker_volumes
})
@Composable internal fun resourceActionLabel(action: DockerResourceAction): String = stringResource(when (action) {
    DockerResourceAction.CreateContainer -> R.string.docker_resources_create_container; DockerResourceAction.RenameContainer -> R.string.docker_resources_rename
    DockerResourceAction.Start -> R.string.docker_start; DockerResourceAction.Stop -> R.string.docker_stop; DockerResourceAction.Restart -> R.string.docker_restart
    DockerResourceAction.Pause -> R.string.docker_resources_pause; DockerResourceAction.Unpause -> R.string.docker_resources_unpause
    DockerResourceAction.DeleteContainer -> R.string.docker_resources_delete_container; DockerResourceAction.PullImage -> R.string.docker_resources_pull
    DockerResourceAction.BuildImage -> R.string.docker_build_action
    DockerResourceAction.ImportImage -> R.string.docker_resources_import
    DockerResourceAction.DeleteImage -> R.string.docker_resources_delete_image; DockerResourceAction.CreateNetwork -> R.string.docker_resources_create_network
    DockerResourceAction.DeleteNetwork -> R.string.docker_resources_delete_network; DockerResourceAction.CreateVolume -> R.string.docker_resources_create_volume; DockerResourceAction.DeleteVolume -> R.string.docker_resources_delete_volume
})

@Composable
private fun DockerResolutionActions(model: DockerResourceViewModel, snapshot: DockerResourceState, current: () -> Boolean) {
    TextButton(enabled = !snapshot.busy, onClick = { if (current()) model.findResolutions() }) {
        Text(stringResource(R.string.docker_resolution_find))
    }
    snapshot.accepted?.let { Text(stringResource(R.string.docker_resolution_accepted, it)) }
    snapshot.unresolved?.let { rows ->
        if (rows.isEmpty() && snapshot.accepted == null) Text(stringResource(R.string.docker_resolution_empty))
        rows.forEach { row ->
            Text(row.resource + " · " + row.operationId)
            TextButton(enabled = !snapshot.busy, onClick = { if (current()) model.reviewResolution(row) }) {
                Text(stringResource(R.string.docker_resolution_review))
            }
        }
    }
    snapshot.resolution?.let { review ->
        val dismiss = { if (model.state.resolution === review) model.withdrawReview(snapshot.owner) }
        AlertDialog(onDismissRequest = dismiss, title = { Text(stringResource(R.string.docker_resolution_review)) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    Text(stringResource(when (review.effect) {
                        "expected" -> R.string.docker_resolution_expected
                        "unchanged" -> R.string.docker_resolution_unchanged
                        else -> R.string.docker_resolution_diverged
                    }))
                    Text(stringResource(R.string.docker_resolution_facts, review.target.resource, review.action, review.identity,
                        review.observedState, review.observedId ?: "—", review.observedName ?: "—", review.beforeRevision,
                        review.currentRevision, review.target.operationId))
                }
            },
            dismissButton = { TextButton(onClick = dismiss) { Text(stringResource(R.string.common_cancel)) } },
            confirmButton = {
                Button(enabled = !snapshot.busy, onClick = { if (current()) model.acceptResolution(review) }) {
                    Text(stringResource(R.string.docker_resolution_accept))
                }
            })
    }
}
