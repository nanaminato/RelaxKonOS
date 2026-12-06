package app.relaxkonos.mobile.core.net

import android.os.Build

/**
 * Kotlin implementation of the RelaxKonOS REST wire contract. Route names, JSON property names and
 * enum values must stay synchronized with `RelaxKonOS.Protocol`.
 *
 * The client is deliberately stateless: the current server address and access token are supplied by
 * `AuthSession`, which is also the only place that decides when a refresh happens.
 */
class RelaxKonApi(
    clientVersion: String,
    deviceName: String = "${Build.MANUFACTURER} ${Build.MODEL}".trim(),
) : RelaxKonGateway,
    RelaxKonAuthGateway by RelaxKonAuthApi(clientVersion, deviceName),
    RelaxKonFilesGateway by RelaxKonFilesApi,
    RelaxKonCloudStorageGateway by RelaxKonCloudStorageApi,
    RelaxKonComponentsGateway by RelaxKonComponentsApi,
    RelaxKonHostGateway by RelaxKonHostApi,
    RelaxKonProxyGateway by RelaxKonProxyApi,
    RelaxKonOperationsGateway by RelaxKonOperationsApi,
    RelaxKonTunnelsGateway by RelaxKonTunnelsApi,
    RelaxKonWebPublishingGateway by RelaxKonWebPublishingApi,
    RelaxKonDockerGateway by RelaxKonDockerApi,
    RelaxKonDeploymentsGateway by RelaxKonDeploymentsApi
