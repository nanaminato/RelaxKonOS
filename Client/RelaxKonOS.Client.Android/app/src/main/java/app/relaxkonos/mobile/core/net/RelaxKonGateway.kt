package app.relaxkonos.mobile.core.net

import java.io.OutputStream

/**
 * Where the body of a download is written.
 *
 * The transport knows how to fetch bytes and nothing about where they belong, which is what keeps
 * `MediaStore`, the cache and any future destination out of the HTTP layer. The stream is opened only
 * after the server has accepted the request, so a refused download never creates a file, and it
 * belongs to the caller, which closes it.
 */
fun interface DownloadSink {
    fun open(): OutputStream
}

/**
 * The REST surface the app depends on. Declared as an interface so `AuthSession`, the repositories
 * and their unit tests can substitute a fake instead of a live server.
 *
 * The implementation is [RelaxKonApi]; domain gateways group the same operations by responsibility.
 */
interface RelaxKonGateway :
    RelaxKonAuthGateway,
    RelaxKonFilesGateway,
    RelaxKonCloudStorageGateway,
    RelaxKonComponentsGateway,
    RelaxKonHostGateway,
    RelaxKonProxyGateway,
    RelaxKonOperationsGateway,
    RelaxKonTunnelsGateway,
    RelaxKonWebPublishingGateway,
    RelaxKonDockerGateway,
    RelaxKonDeploymentsGateway
