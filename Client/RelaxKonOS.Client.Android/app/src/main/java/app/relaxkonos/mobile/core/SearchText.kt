package app.relaxkonos.mobile.core

/** Only for matching. Keep display strings, paths and file type checks unchanged. */
internal fun String.foldSearchWidth(): String {
    if (none { it in '！'..'～' || it == '　' }) return this
    return buildString(length) {
        for (ch in this@foldSearchWidth) append(when (ch) {
            in '！'..'～' -> ch - 0xFEE0
            '　' -> ' '
            else -> ch
        })
    }
}
