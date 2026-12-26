package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.AuthSession
import app.relaxkonos.mobile.core.auth.SessionState
import app.relaxkonos.mobile.core.net.*
import java.io.File
import java.io.FileOutputStream
import java.security.KeyStore
import java.security.MessageDigest
import java.time.Instant
import java.util.UUID
import javax.crypto.SecretKey
import kotlinx.coroutines.*
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray

class NativeNginxRepository(
    private val gateway: RelaxKonGateway,
    private val session: AuthSession,
    private val elevations: ElevationRepository,
    private val directory: File
) {
    private val mutex = Mutex()

    private fun verify(owner: SessionState.Active) {
        if (session.state.value !== owner) throw CancellationException("Nginx session changed")
        require(ServerCapabilities.WEB_SERVER in owner.capabilities && owner.privilegedOperations)
    }

    private fun file(owner: SessionState.Active): File {
        val identity = JSONArray(listOf(owner.serviceId, owner.userName, owner.workspaceId)).toString()
        val name = MessageDigest.getInstance("SHA-256").digest(identity.toByteArray()).joinToString("") { "%02x".format(it) }
        return File(directory, "nginx-$name.pending")
    }

    private fun key(create: Boolean): SecretKey {
        val alias = "nginx-native-receipt"
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey(alias, null) as? SecretKey)?.let { return it }
        check(create)
        return javax.crypto.KeyGenerator.getInstance("AES", "AndroidKeyStore").apply {
            init(android.security.keystore.KeyGenParameterSpec.Builder(alias,
                android.security.keystore.KeyProperties.PURPOSE_ENCRYPT or android.security.keystore.KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes("GCM").setEncryptionPaddings("NoPadding").build())
        }.generateKey()
    }

    suspend fun pending(owner: SessionState.Active): String? = withContext(Dispatchers.IO) {
        verify(owner)
        val target = file(owner)
        if (!target.exists()) return@withContext null
        require(target.length() == 64L)
        InstallationRoutes.canonicalId(PendingOperationCipher.decrypt(key(false), target.readBytes(), target.name))
            .also { verify(owner) }
    }

    suspend fun preview(owner: SessionState.Active, intent: NginxFieldIntent): ApiResult<NginxFieldReview> {
        verify(owner)
        check(pending(owner) == null)
        return session.authenticated { url, token ->
            verify(owner)
            gateway.previewNativeField(url, token, intent)
        }.also { verify(owner) }
    }

    suspend fun confirm(owner: SessionState.Active, review: NginxFieldReview, provider: ElevationAnswerProvider) = mutex.withLock {
        verify(owner)
        check(pending(owner) == null && review.expires > Instant.now())
        if (elevations.elevateHost("nginxConfigurationWrite", review.intent.instance, provider, tryAutomatic = true)
            !is ElevationOutcome.Granted) return@withLock ApiResult.Problem(403, ProblemCodes.ELEVATION_REQUIRED, null)
        verify(owner)
        val id = UUID.randomUUID().toString()
        var dispatched = false
        val response = session.authenticated { url, token ->
            verify(owner)
            check(!dispatched && review.expires > Instant.now())
            withContext(Dispatchers.IO) {
                val target = file(owner)
                val staged = File.createTempFile("nginx-", ".tmp", directory)
                try {
                    FileOutputStream(staged).use {
                        it.write(PendingOperationCipher.encrypt(key(true), id, target.name))
                        it.fd.sync()
                    }
                    verify(owner)
                    check(!target.exists() && staged.renameTo(target))
                } finally { staged.delete() }
            }
            verify(owner)
            dispatched = true
            gateway.applyNativeField(url, token, review, id)
        }
        verify(owner)
        if (response is ApiResult.Success) finish(owner, id, response) else if (dispatched) lookup(owner, id) else response
    }

    suspend fun query(owner: SessionState.Active) = mutex.withLock { lookup(owner, requireNotNull(pending(owner))) }

    private suspend fun lookup(owner: SessionState.Active, id: String): ApiResult<NginxFieldReceipt> {
        verify(owner)
        val result = session.authenticated { url, token ->
            verify(owner)
            gateway.nativeFieldReceipt(url, token, id)
        }
        return finish(owner, id, result)
    }

    private suspend fun finish(owner: SessionState.Active, id: String, result: ApiResult<NginxFieldReceipt>): ApiResult<NginxFieldReceipt> {
        verify(owner)
        if (result is ApiResult.Success) {
            require(result.value.id == id)
            if (!result.value.pending) withContext(Dispatchers.IO) {
                check(pending(owner) == id)
                verify(owner)
                check(file(owner).delete())
            }
        }
        return result
    }
}
