package app.relaxkonos.mobile.ui.more

import app.relaxkonos.mobile.ui.common.foldCatalogWidth
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.Locale
import kotlin.math.abs

/**
 * The suggestion list and the offset labels of the host time-zone editor.
 *
 * This lives outside the composable because the interesting part is a decision, not a layout: the
 * host answers with a few hundred IDs in its own order, and offering their alphabetical head — which
 * is what the field used to do — tells the user nothing. Keeping the choice here also makes the
 * ranking and the featured set unit-testable, which a `@Composable` is not.
 */
internal object HostTimeZoneChoices {
    /** How many filtered IDs the inline list shows at once; the page documentation promises twelve. */
    const val limit = 12

    /**
     * The IANA areas, in the order the picker lists them.
     *
     * This is the database's own first segment rather than a translation table: the heading of a group
     * and the prefix of the IDs under it have to agree, and only the ID itself can guarantee that.
     */
    private val areas = listOf("Africa", "America", "Antarctica", "Arctic", "Asia", "Atlantic",
        "Australia", "Europe", "Indian", "Pacific", "Etc")

    /** The heading for IDs with no area segment, such as `UTC`, and for areas this build does not know. */
    const val otherArea = "other"

    /** One picker heading with the IDs under it, in the order the host sent them. */
    data class Region(val area: String, val zones: List<String>)

    /**
     * Every ID the host listed, grouped by area, empty groups dropped.
     *
     * The picker needs this because search alone is not a choice: a user who does not know that
     * Shanghai lives under `Asia` — or that the host's list has 419 entries — has nothing to type.
     * Grouping keeps a few hundred rows scannable while leaving the host's ordering intact inside a
     * group, so the same data reads the same way here as it does in the field's filter.
     */
    fun regions(zones: List<String>): List<Region> =
        (areas + otherArea).mapNotNull { area ->
            val members = zones.filter { areaOf(it) == area }
            if (members.isEmpty()) null else Region(area, members)
        }

    /**
     * Zero-offset IDs, in the spellings hosts actually use.
     *
     * Not derived from an offset calculation on purpose: `Africa/Abidjan` is UTC+00:00 too, and
     * picking it to mean "no offset" would be a coincidence rather than a choice.
     */
    private val universal = listOf("UTC", "Etc/UTC", "Etc/GMT", "GMT")

    /**
     * The IDs to offer under the field, best first.
     *
     * An empty query is not a search, so it gets the three IDs this page is actually about: what the
     * host runs now, what this phone runs now, and a zero-offset ID. That answer is short, and it
     * covers both reasons to be on this page — the host clock is wrong, or it disagrees with the
     * phone. A non-empty query searches the host's whole list instead, exact matches first.
     *
     * Only IDs the host listed are ever returned: previewing anything else is refused by the server,
     * so offering it would be a dead end.
     */
    fun suggestions(atEpochMillis: Long?, zones: List<String>, query: String, hostZone: String, deviceZone: String): List<String> {
        val needle = query.trim()
        if (needle.isEmpty()) {
            return (listOf(hostZone, deviceZone) + universal)
                .filter { it.isNotEmpty() && it in zones }
                .distinct()
                .take(limit)
        }
        return matches(atEpochMillis, zones, needle).take(limit)
    }

    /**
     * Every ID the query matches, best first and without the [limit].
     *
     * The picker has a screen of its own, so it can afford to show a whole area's worth of matches
     * instead of the twelve the inline list can fit; the ranking is the same, which is why it lives
     * here rather than being written twice.
     */
    fun matches(atEpochMillis: Long?, zones: List<String>, query: String): List<String> {
        val needle = query.trim()
        if (needle.isEmpty()) return emptyList()
        val search = ZoneSearch(needle, atEpochMillis)
        return zones.mapNotNull { zone -> search.rank(zone)?.let { it to zone } }
            .sortedWith(compareBy<Pair<Int, String>> { it.first }.thenBy(String.CASE_INSENSITIVE_ORDER) { it.second })
            .map { it.second }
    }

    private fun areaOf(zone: String) = zone.substringBefore('/', "").takeIf { it in areas } ?: otherArea

    fun matchCount(atEpochMillis: Long?, zones: List<String>, query: String): Int {
        if (query.isBlank()) return 0
        val search = ZoneSearch(query.trim(), atEpochMillis)
        return zones.count { search.rank(it) != null }
    }

    private val spaces = Regex("""[\s\p{Z}]+""")

    // Normalize only for matching. The selected value must be the server's original ID.
    private val offsetToken = Regex("""(?:UTC)?[+-][0-9]{1,2}(?::[0-9]{0,2})?""", RegexOption.IGNORE_CASE)

    private class ZoneSearch(private val raw: String, private val atEpochMillis: Long?) {
        private val terms = raw.foldCatalogWidth().split(spaces)
        private val offset = terms.firstOrNull(offsetToken::matches)
        private val names = terms.filterNot { it == offset }
        private val needle = names.joinToString("_")
        private val prefix = offset?.let {
            val signed = it.uppercase(Locale.ROOT).removePrefix("UTC")
            val hour = signed.substring(1).substringBefore(':')
            "UTC" + signed.first() + hour.padStart(2, '0') + signed.drop(1 + hour.length)
        }

        fun rank(zone: String): Int? {
            if (zone.equals(raw, ignoreCase = true)) return 0
            if (prefix != null) {
                val label = offsetLabel(zone, atEpochMillis) ?: return null
                if (!label.startsWith(prefix)) return null
                if (needle.isEmpty()) return 1
            }
            val id = zone.replace(spaces, "_")
            return when {
                id.equals(needle, ignoreCase = true) -> 1
                id.startsWith(needle, ignoreCase = true) -> 2
                id.substringAfter('/').startsWith(needle, ignoreCase = true) ||
                    id.substringAfterLast('/').startsWith(needle, ignoreCase = true) -> 3
                id.contains(needle, ignoreCase = true) -> 4
                names.size > 1 && names.all { id.contains(it, ignoreCase = true) } -> 5
                else -> null
            }
        }
    }

    fun observedLabel(zoneId: String, atEpochMillis: Long?, locale: Locale): String? {
        if (atEpochMillis == null) return null
        val zone = runCatching { ZoneId.of(zoneId) }.getOrNull() ?: return null
        return DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT)
            .withLocale(locale).withZone(zone).format(Instant.ofEpochMilli(atEpochMillis))
    }

    /**
     * `UTC+08:00` for an ID, or `null` when this phone cannot resolve an ID the host offered.
     *
     * The offset is what makes a bare ID readable: `Etc/UTC` and `Pacific/Kiritimati` are the same
     * kind of string, and only the offset says which one the host is actually on. A host whose tzdata
     * is newer than the phone's can name an ID this build does not know, and that is a missing label
     * rather than a failure.
     */
    fun offsetLabel(zoneId: String, atEpochMillis: Long?): String? {
        if (atEpochMillis == null) return null
        val minutes = runCatching {
            ZoneId.of(zoneId).rules.getOffset(Instant.ofEpochMilli(atEpochMillis)).totalSeconds / 60
        }.getOrNull() ?: return null
        val absolute = abs(minutes)
        return "UTC${if (minutes < 0) "-" else "+"}%02d:%02d".format(Locale.ROOT, absolute / 60, absolute % 60)
    }
}
