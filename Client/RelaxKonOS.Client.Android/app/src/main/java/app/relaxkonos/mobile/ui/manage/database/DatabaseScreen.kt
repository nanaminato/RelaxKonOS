package app.relaxkonos.mobile.ui.manage.database

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.ui.platform.testTag
import app.relaxkonos.mobile.core.auth.SessionState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.*
import app.relaxkonos.mobile.ui.common.*
import app.relaxkonos.mobile.ui.theme.Spacing
import kotlinx.coroutines.awaitCancellation

@Composable
fun DatabaseScreen(onBack: () -> Unit, modifier: Modifier = Modifier) {
    val container = appContainer()
    val owner = container.session.state.collectAsStateValue() as? SessionState.Active
    val model: DatabaseViewModel = viewModel(factory = viewModelFactory {
        initializer { DatabaseViewModel(container.session, container.databases) }
    })
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(owner, lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            try {
                if (owner != null) model.refresh(owner, DatabaseEngine.PostgreSql)
                awaitCancellation()
            } finally {
                model.clear()
            }
        }
    }
    if (owner == null || ServerCapabilities.DATABASE !in owner.capabilities) {
        Text(stringResource(R.string.database_denied), modifier.padding(Spacing.lg))
        return
    }
    val state = model.state.takeIf { it.owner === owner } ?: DatabaseState()
    val selected = state.selected
    BackHandler(enabled = selected != null) { model.select(null) }
    WorkspaceFrame(
        title = stringResource(R.string.database_title),
        pages = listOf(WorkspaceDestination(DatabaseEngine.PostgreSql.segment, R.string.database_pg),
            WorkspaceDestination(DatabaseEngine.MySql.segment, R.string.database_mysql)),
        selected = state.engine.segment,
        onSelect = { id ->
            if (id != state.engine.segment) model.refresh(owner, DatabaseEngine.entries.single { it.segment == id })
        },
        onBack = { if (selected != null) model.select(null) else onBack() },
        modifier = modifier,
    ) {
        PageActionRow(refresh = {
            TextButton(onClick = { model.refresh(owner, state.engine) }, enabled = !state.busy) {
                ActionLabel(R.string.common_refresh)
            }
        })
        RefreshProgressIndicator(visible = state.busy)
        key(state.engine, selected) {
            LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(Spacing.lg),
                verticalArrangement = Arrangement.spacedBy(Spacing.md)) {
                state.error?.let { error ->
                    item {
                        Text(stringResource(when (error) {
                            DatabaseError.Changed -> R.string.database_changed
                            DatabaseError.Denied -> R.string.database_denied
                            DatabaseError.Authentication -> R.string.database_auth
                            DatabaseError.Unavailable -> R.string.database_unavailable
                            DatabaseError.Failed -> R.string.database_failed
                        }), color = MaterialTheme.colorScheme.error)
                    }
                }
                if (selected == null) {
                    state.inventory?.let { inventory ->
                        item { Coverage(inventory, R.string.database_empty) }
                        itemsIndexed(inventory.rows) { index, row ->
                            SectionCard(row.name, subtitle = sourceAndService(row)) {
                                OutlinedButton(onClick = { model.select(row) }, modifier = Modifier.testTag("database-row-$index")) {
                                    ActionLabel(R.string.database_details)
                                }
                            }
                        }
                    }
                } else {
                    item {
                        SectionCard(selected.name, subtitle = sourceAndService(selected)) {
                            if (!selected.canTest) {
                                Text(stringResource(when (selected.credential) {
                                    "missing" -> R.string.database_missing
                                    "keyUnavailable" -> R.string.database_key
                                    "revoked" -> R.string.database_revoked
                                    else -> R.string.database_disabled
                                }))
                            } else {
                                Text(stringResource(R.string.database_scope))
                                Button(onClick = { model.test(selected) }, enabled = !state.busy) {
                                    ActionLabel(R.string.database_test)
                                }
                            }
                            state.connection?.let { verified ->
                                Text(stringResource(R.string.database_verified))
                                verified.version?.let { Text(stringResource(R.string.database_version, it)) }
                                if (selected.canObserve) {
                                    OutlinedButton(onClick = { model.read(verified) }, enabled = !state.busy) {
                                        ActionLabel(R.string.database_read)
                                    }
                                } else Text(stringResource(R.string.database_no_read))
                            }
                        }
                    }
                    state.objects?.let { objects ->
                        item { Coverage(objects, R.string.database_no_objects) }
                        items(objects.rows) { row ->
                            ListItem(headlineContent = { Text(row.name) }, supportingContent = {
                                Text(stringResource(when (row.kind) {
                                    "database" -> R.string.database_kind_db
                                    "schema" -> R.string.database_kind_schema
                                    else -> R.string.database_kind_table
                                }))
                            })
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun sourceAndService(row: DatabaseInstance) = stringResource(R.string.database_summary,
    stringResource(when (row.source) {
        "nativeService" -> R.string.database_native
        "container" -> R.string.database_container
        else -> R.string.database_remote
    }),
    stringResource(when (row.service) {
        "running" -> R.string.database_running
        "stopped" -> R.string.database_stopped
        "unavailable" -> R.string.database_service_unavailable
        "unsupported" -> R.string.database_service_unsupported
        else -> R.string.database_unknown
    }))

@Composable
private fun Coverage(rows: DatabaseList<*>, empty: Int) {
    val label = when (rows.outcome) {
        "partial" -> R.string.database_partial
        "unavailable" -> R.string.database_unavailable
        "unsupported" -> R.string.database_unsupported
        else -> if (rows.rows.isEmpty()) empty else return
    }
    Text(stringResource(label))
}
