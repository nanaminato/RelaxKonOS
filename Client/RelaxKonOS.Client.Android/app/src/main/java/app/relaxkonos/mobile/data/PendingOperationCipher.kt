package app.relaxkonos.mobile.data

import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/** The journal identity prevents moving a valid request to another server/account/workspace. */
internal object PendingOperationCipher {
    fun encrypt(key: SecretKey, text: String, identity: String) = seal(key, text.toByteArray(Charsets.UTF_8), identity)
    fun seal(key: SecretKey, payload: ByteArray, identity: String): ByteArray = Cipher.getInstance("AES/GCM/NoPadding").run {
        init(Cipher.ENCRYPT_MODE, key)
        updateAAD(identity.toByteArray(Charsets.UTF_8))
        iv + doFinal(payload)
    }
    fun decrypt(key: SecretKey, bytes: ByteArray, identity: String) = String(open(key, bytes, identity), Charsets.UTF_8)
    fun open(key: SecretKey, bytes: ByteArray, identity: String): ByteArray = Cipher.getInstance("AES/GCM/NoPadding").run {
        require(bytes.size >= 28)
        init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, bytes.copyOfRange(0, 12)))
        updateAAD(identity.toByteArray(Charsets.UTF_8))
        doFinal(bytes.copyOfRange(12, bytes.size))
    }
}

internal fun pendingOperationKey(alias: String, create: Boolean): SecretKey {
    val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
    (store.getKey(alias, null) as? SecretKey)?.let { return it }
    check(create)
    return javax.crypto.KeyGenerator.getInstance("AES", "AndroidKeyStore").apply {
        init(android.security.keystore.KeyGenParameterSpec.Builder(alias,
            android.security.keystore.KeyProperties.PURPOSE_ENCRYPT or android.security.keystore.KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes("GCM").setEncryptionPaddings("NoPadding").build())
    }.generateKey()
}
