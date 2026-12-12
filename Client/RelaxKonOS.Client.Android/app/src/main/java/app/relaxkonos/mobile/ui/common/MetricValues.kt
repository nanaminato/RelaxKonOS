package app.relaxkonos.mobile.ui.common

internal fun Double?.validPercent(): Double? = this?.takeIf { it in 0.0..100.0 }

internal fun capacityPercent(used: Long, total: Long): Double? =
    if (total > 0 && used in 0..total) used.toDouble() / total * 100 else null
