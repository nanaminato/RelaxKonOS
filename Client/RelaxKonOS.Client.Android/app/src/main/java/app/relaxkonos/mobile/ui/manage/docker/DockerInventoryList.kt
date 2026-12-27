package app.relaxkonos.mobile.ui.manage.docker

import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.ui.res.stringResource
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.core.net.ApiResult
import app.relaxkonos.mobile.core.net.DockerInventory
import app.relaxkonos.mobile.ui.common.ActivityIndicator
import app.relaxkonos.mobile.ui.common.SectionCard

internal fun LazyListScope.dockerInventory(result: ApiResult<DockerInventory>?,
    openSource: ((DockerInventory.Project) -> Unit)? = null) {
    if (result !is ApiResult.Success) {
        item {
            SectionCard(stringResource(R.string.docker_inventory_title)) {
                if (result == null) ActivityIndicator(stringResource(R.string.common_loading))
                else Text(stringResource(R.string.docker_list_failed), color = MaterialTheme.colorScheme.error)
            }
        }
        return
    }
    val snapshot = result.value
    fun heading(title: Int, coverage: String, empty: Boolean) {
        item {
            SectionCard(stringResource(title)) {
                val label = when (coverage) {
                    "partial" -> if (title == R.string.docker_inventory_title || title == R.string.docker_inventory_projects) R.string.docker_inventory_partial else null
                    "unsupported" -> R.string.docker_inventory_unsupported
                    "complete" -> if (empty) R.string.docker_empty_resources else null
                    else -> R.string.docker_inventory_unavailable
                }
                if (label != null) Text(stringResource(label))
            }
        }
    }
    val kinds = listOf("container" to R.string.docker_containers, "image" to R.string.docker_images,
        "network" to R.string.docker_networks, "volume" to R.string.docker_volumes)
    if (snapshot.resourceCoverage !in setOf("partial", "complete")) {
        heading(R.string.docker_inventory_title, snapshot.resourceCoverage, false)
    } else {
        if (snapshot.resourceCoverage == "partial") heading(R.string.docker_inventory_title, "partial", false)
        for ((kind, title) in kinds) {
            val entries = snapshot.resources.entries.filter { it.value.kind == kind }
            if (entries.isEmpty() && snapshot.resourceCoverage == "partial") continue
            heading(title, snapshot.resourceCoverage, entries.isEmpty())
            items(entries, key = { it.key }) { (_, row) ->
                val usage = row.consumers.joinToString { snapshot.resources.getValue(it).name }
                Text(listOfNotNull(row.name, row.state.takeIf(String::isNotBlank),
                    usage.takeIf(String::isNotEmpty)?.let { stringResource(R.string.docker_inventory_consumers, it) })
                    .joinToString(" · "))
            }
        }
    }
    heading(R.string.docker_inventory_projects, snapshot.projectCoverage, snapshot.projects.isEmpty())
    items(snapshot.projects) { project ->
        SectionCard(project.name?.takeIf(String::isNotBlank) ?: stringResource(R.string.docker_inventory_conflict)) {
            if (project.conflict && !project.name.isNullOrBlank()) Text(stringResource(R.string.docker_inventory_conflict))
            if (project.missing.isNotEmpty()) Text(stringResource(R.string.docker_inventory_missing))
            if (openSource != null && project.sourceTarget != null) {
                TextButton(onClick = { openSource(project) }) { Text(stringResource(R.string.docker_source_open, project.name.orEmpty())) }
            }
            for (member in project.members) {
                val container = snapshot.resources.getValue(member.container)
                Text(listOfNotNull(member.service, container.name, container.state).joinToString(" · "))
            }
        }
    }
}
