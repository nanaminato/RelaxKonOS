package app.relaxkonos.mobile.ui.connect

import androidx.compose.runtime.Composable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.res.stringResource
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.fragment.app.FragmentActivity
import app.relaxkonos.mobile.R
import app.relaxkonos.mobile.ui.common.PasswordTextField

@Composable
fun LoginTunnelOptions(viewModel: LoginViewModel, activity: FragmentActivity, portFocus: FocusRequester) {
    val tunnel = viewModel.tunnel
    LoginCheckboxRow(tunnel.enabled, stringResource(R.string.login_tunnel_toggle), !viewModel.isLoggingIn) {
        tunnel.close(); tunnel.clearCredential(); tunnel.enabled = it
    }
    if (!tunnel.enabled) return
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        tunnel.statusResource?.let { Text(stringResource(it)) }
        Text(stringResource(R.string.login_tunnel_hint), style = MaterialTheme.typography.bodySmall)
        tunnel.profiles.forEach { profile ->
            TextButton(enabled = !viewModel.isLoggingIn, onClick = { tunnel.select(profile); viewModel.changeServer(profile.remoteUrl) }) {
                Text(profile.displayText)
            }
        }
        TunnelConfiguration(tunnel, viewModel.identifier, !viewModel.isLoggingIn, Modifier.focusRequester(portFocus))
        OutlinedButton(onClick = { viewModel.testTunnel(activity) }, enabled = !viewModel.isLoggingIn) {
            Text(stringResource(R.string.login_tunnel_test))
        }
    }
}


@Composable
internal fun TunnelConfiguration(tunnel: LoginTunnelController, identifier: String, enabled: Boolean, portModifier: Modifier = Modifier) {
    val expanded = tunnel.configurationOpen
    val invalidPort = tunnel.invalidPort
    TextButton(onClick = { tunnel.configurationOpen = !expanded }, enabled = enabled && (!expanded || !invalidPort)) {
        Text(stringResource(if (expanded) R.string.common_collapse else R.string.login_tunnel_configure))
    }
    if (!expanded) {
        val host = tunnel.host.trim()
        if (host.isNotEmpty()) {
            val user = (if (tunnel.useServerCredentials) identifier else tunnel.userName).trim()
            val endpoint = buildString {
                if (user.isNotEmpty()) append(user).append('@')
                if (':' in host && !host.startsWith('[')) append("[$host]") else append(host)
                if (tunnel.port.isNotBlank()) append(':').append(tunnel.port.trim())
            }
            Text(endpoint, style = MaterialTheme.typography.bodySmall)
        }
        return
    }
    OutlinedTextField(value = tunnel.host, onValueChange = { tunnel.host = it },
        label = { Text(stringResource(R.string.login_tunnel_host)) },
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Next, autoCorrectEnabled = false),
        singleLine = true, enabled = enabled, modifier = Modifier.fillMaxWidth())
    OutlinedTextField(value = tunnel.port, onValueChange = { tunnel.port = it },
        label = { Text(stringResource(R.string.login_tunnel_port)) },
        isError = invalidPort,
        supportingText = if (invalidPort) {
            { Text(stringResource(R.string.login_tunnel_invalid_port)) }
        } else null,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
        singleLine = true, enabled = enabled, modifier = portModifier.fillMaxWidth())
    LoginCheckboxRow(tunnel.useServerCredentials, stringResource(R.string.login_tunnel_reuse_server), enabled) {
        tunnel.setReuseServerCredentials(it)
    }
    if (tunnel.useServerCredentials) {
        Text(stringResource(R.string.login_tunnel_reuse_hint), style = MaterialTheme.typography.bodySmall)
    } else {
        OutlinedTextField(value = tunnel.userName, onValueChange = { tunnel.userName = it },
            label = { Text(stringResource(R.string.login_tunnel_user)) },
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next, autoCorrectEnabled = false),
            singleLine = true, enabled = enabled, modifier = Modifier.fillMaxWidth())
        TunnelCredentialFields(tunnel, enabled)
        LoginCheckboxRow(tunnel.rememberCredential, stringResource(R.string.login_tunnel_remember), enabled) {
            tunnel.rememberCredential = it
        }
    }
}

@Composable
internal fun TunnelCredentialFields(tunnel: LoginTunnelController, enabled: Boolean) {
    LoginCheckboxRow(tunnel.usePrivateKey, stringResource(R.string.login_tunnel_key), enabled, tunnel::choosePrivateKey)
    if (tunnel.usePrivateKey) {
        OutlinedTextField(
            value = tunnel.secret, onValueChange = { tunnel.secret = it },
            label = { Text(stringResource(R.string.login_tunnel_private_key)) },
            visualTransformation = PasswordVisualTransformation(),
            enabled = enabled, modifier = Modifier.fillMaxWidth(), minLines = 3, maxLines = 5,
        )
        PasswordTextField(
            value = tunnel.passphrase, onValueChange = { tunnel.passphrase = it },
            label = stringResource(R.string.login_tunnel_passphrase), enabled = enabled,
        )
    } else {
        PasswordTextField(
            value = tunnel.secret, onValueChange = { tunnel.secret = it },
            label = stringResource(R.string.server_center_ssh_password), enabled = enabled,
        )
    }
}
