package app.relaxkonos.mobile.data

import app.relaxkonos.mobile.core.auth.SessionState
import java.io.*

/** Lookup facts and a digest only. Site definitions, filesystem paths and certificate material are not persisted. */
data class PendingSiteMutation(val serviceId: String, val account: String, val workspaceId: String, val operationId: String, val serverId: String,
    val siteId: String, val delete: Boolean, val fingerprint: String, val expectedUpdatedAt: String?, val attempted: Boolean = false)
class FileSiteMutationStorage(private val directory: File,
    private val key: (Boolean) -> javax.crypto.SecretKey = { pendingOperationKey("nginx-publication-journal", it) }
) : InstallationRequestStorage {
    private val file get() = File(directory, "web-site-mutations.bin")
    override fun read() = file.takeIf { it.exists() }?.let {
        require(it.isFile)
        PendingOperationCipher.open(key(false), it.readBytes(), it.name)
    }
    override fun write(bytes: ByteArray) {
        directory.mkdirs()
        val payload = PendingOperationCipher.seal(key(!file.exists()), bytes, file.name)
        val temporary = File(directory, "web-site-mutations.bin.tmp")
        try {
            FileOutputStream(temporary).use { it.write(payload); it.fd.sync() }
            check(temporary.renameTo(file))
        } finally {
            temporary.delete()
        }
    }
}
class WebSiteMutationJournal(private val storage: InstallationRequestStorage) {
    @Synchronized fun pending(owner: SessionState.Active) = read().filter { it.serviceId == owner.serviceId && it.account == owner.userName && it.workspaceId == owner.workspaceId }
    @Synchronized fun begin(entry: PendingSiteMutation): PendingSiteMutation {
        val entries = read()
        val original = entries.firstOrNull { same(it, entry) }
        if (original != null) { require(original.fingerprint == entry.fingerprint && original.delete == entry.delete); return original }
        require(entries.size < 100)
        write(entries + entry.copy(attempted = true)); return entry
    }
    @Synchronized fun complete(entry: PendingSiteMutation) = write(read().filterNot { same(it, entry) && it.operationId == entry.operationId })
    private fun same(a: PendingSiteMutation, b: PendingSiteMutation) = a.serviceId == b.serviceId && a.account == b.account && a.workspaceId == b.workspaceId && a.serverId == b.serverId && a.siteId == b.siteId
    private fun read(): List<PendingSiteMutation> {
        val bytes = storage.read() ?: return emptyList()
        return DataInputStream(ByteArrayInputStream(bytes)).use { input ->
            require(input.readInt() == 0x524B5332)
            val count = input.readInt().also { require(it in 0..100) }
            List(count) { PendingSiteMutation(input.readUTF(), input.readUTF(), input.readUTF(),
                app.relaxkonos.mobile.core.net.publicationId(input.readUTF()), input.readUTF(), input.readUTF(), input.readBoolean(),
                input.readUTF(), input.readUTF().takeIf(String::isNotEmpty), input.readBoolean().also { require(it) }) }.also { require(input.read() == -1) }
        }
    }
    private fun write(entries: List<PendingSiteMutation>) {
        val bytes = ByteArrayOutputStream()
        DataOutputStream(bytes).use { output ->
            output.writeInt(0x524B5332); output.writeInt(entries.size)
            entries.forEach { output.writeUTF(it.serviceId); output.writeUTF(it.account); output.writeUTF(it.workspaceId)
                output.writeUTF(it.operationId); output.writeUTF(it.serverId); output.writeUTF(it.siteId)
                output.writeBoolean(it.delete); output.writeUTF(it.fingerprint); output.writeUTF(it.expectedUpdatedAt.orEmpty()); output.writeBoolean(it.attempted) }
        }
        storage.write(bytes.toByteArray())
    }
}
