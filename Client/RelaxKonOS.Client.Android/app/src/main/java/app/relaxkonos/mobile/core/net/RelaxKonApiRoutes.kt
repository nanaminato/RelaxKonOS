package app.relaxkonos.mobile.core.net

/** Route constants mirroring `AuthApiRoutes`. */
internal object AuthRoutes {
    private const val V1 = "/api/v1.0"
    const val LOGIN = "$V1/auth/login"
    const val REFRESH = "$V1/auth/refresh"
    const val LOGOUT = "$V1/auth/logout"
}

/** Route constant mirroring `ServerApiRoutes.HostOperatingSystem`; the one anonymous server route. */
internal object ServerHostRoutes {
    const val OPERATING_SYSTEM = "/api/v1.0/server/host-operating-system"
}

/** Route constants mirroring `OwnerDeviceKeyApiRoutes`. */
internal object OwnerDeviceRoutes {
    private const val ROOT = "/api/v1.0/auth/owner-devices"
    const val CHALLENGE = "$ROOT/challenge"
    const val SIGN_IN = "$ROOT/sign-in"
    const val ACCEPT_INVITATION = "$ROOT/accept-invitation"
}

/** Route constants mirroring `PrivilegedApiRoutes`. */
internal object PrivilegedRoutes {
    const val ELEVATION = "/api/v1.0/privileged/elevation"
}

/** Route constants mirroring `FileApiRoutes`. */
internal object FileRoutes {
    private const val V1 = "/api/v1.0"
    const val LIST = "$V1/files/list"
    const val PROPERTIES = "$V1/files/properties"
    const val PERMISSIONS = "$V1/files/permissions"
    const val ELEVATION = "$V1/files/elevation"
    const val DIRECTORY = "$V1/files/directory"
    const val DELETE = "$V1/files"
    const val RENAME = "$V1/files/rename"
    const val MOVE = "$V1/files/move"
    const val COPY = "$V1/files/copy"
    const val UPLOAD = "$V1/files/upload"
    const val DOWNLOAD = "$V1/files/download"
    const val THUMBNAIL = "$V1/files/thumbnail"

    /** Resumable upload sessions: POST opens one, GET reads its offset, DELETE abandons it. */
    const val UPLOADS = "$V1/files/uploads"

    /**
     * The session sub-resource and its chunk route, which are the same URL under different methods.
     *
     * [uploadId] is issued by the server as 32 lowercase hex characters, so no escaping is involved;
     * it is never built from anything the user typed.
     */
    fun upload(uploadId: String) = "$UPLOADS/$uploadId"

    fun uploadCommit(uploadId: String) = "${upload(uploadId)}/commit"
}

/** Route constants mirroring `SystemMonitorApiRoutes`. */
internal object SystemRoutes {
    private const val V1 = "/api/v1.0"
    const val PERFORMANCE_SNAPSHOT = "$V1/system/performance/snapshot"
    const val PERFORMANCE_INFO = "$V1/system/performance/info"
    const val PERFORMANCE_HISTORY = "$V1/system/performance/history"
    const val NETWORK_ADDRESSES = "$V1/system/network-addresses"
    const val PROCESS_QUERY = "$V1/system/processes/query"

    fun processKill(pid: Int) = "$V1/system/processes/$pid"
}
