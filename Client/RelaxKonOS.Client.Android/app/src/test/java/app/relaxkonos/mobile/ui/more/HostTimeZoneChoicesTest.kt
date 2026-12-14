package app.relaxkonos.mobile.ui.more

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import org.junit.Assert.assertTrue

/** The host editor offers these IDs; the screenshot regression was the alphabetical head of them. */
private val ZONES = listOf(
    "Africa/Abidjan", "Africa/Accra", "Africa/Addis_Ababa", "Africa/Algiers",
    "America/Sao_Paulo", "America/St_Johns",
    "Asia/Kathmandu", "Asia/Shanghai", "Asia/Tokyo",
    "Etc/UTC", "Europe/London", "Pacific/Kiritimati",
)

/** 2026-01-15T00:00:00Z, an instant with standard offsets in both hemispheres. */
private const val WINTER = 1768435200000L

class HostTimeZoneChoicesTest {
    @Test fun regionCityAndOffsetCanBeCombinedInAnyOrder() {
        val query = "Ｓｈａｎｇ　ＵＴＣ＋８ asia"
        val expected = listOf("Asia/Shanghai")
        assertEquals(expected, HostTimeZoneChoices.matches(WINTER, ZONES, query))
        assertEquals(expected, HostTimeZoneChoices.suggestions(WINTER, ZONES, query, "Etc/UTC", "Asia/Tokyo"))
        assertEquals(1, HostTimeZoneChoices.matchCount(WINTER, ZONES, query))
        assertEquals(emptyList<String>(), HostTimeZoneChoices.matches(WINTER, ZONES, "Shanghai +9 Asia"))
        assertEquals(emptyList<String>(), HostTimeZoneChoices.matches(null, ZONES, query))
        assertEquals(listOf("America/New_York", "America/York_New"),
            HostTimeZoneChoices.matches(null, listOf("America/York_New", "America/New_York"), "New York"))
    }

    @Test fun offsetFiltersUseTheObservationAndKeepOriginalIds() {
        val zones = listOf("America/New_York", "America/Toronto", "Asia/Kathmandu", "Mars/Olympus")
        val summer = java.time.Instant.parse("2026-07-01T12:00:00Z").toEpochMilli()
        assertEquals(listOf("America/New_York"), HostTimeZoneChoices.matches(summer, zones, "new　York utc-04:00"))
        assertEquals(2, HostTimeZoneChoices.matchCount(WINTER, zones, "-5:00"))
        assertEquals(listOf("Asia/Kathmandu"), HostTimeZoneChoices.suggestions(WINTER, zones, "+05:45", "", ""))
        assertTrue(HostTimeZoneChoices.matches(WINTER, zones, "UTC-04:00 York").isEmpty())
        assertTrue(HostTimeZoneChoices.matches(null, zones, "-04:00").isEmpty())
    }

    @Test fun observationUsesHostDateAndRejectsMissingFacts() {
        val locale = java.util.Locale.US
        val date = HostTimeZoneChoices.observedLabel("America/St_Johns", WINTER, locale)!!
        assertEquals("Jan 14, 2026, 8:30 PM", date.replace('\u202f', ' '))
        assertNull(HostTimeZoneChoices.observedLabel("Mars/Olympus", WINTER, locale))
        assertNull(HostTimeZoneChoices.observedLabel("UTC", null, locale))
        assertNull(HostTimeZoneChoices.offsetLabel("Asia/Tokyo", null))
    }

    @Test fun `city words preserve server spelling and match nested city segments`() {
        val zones = listOf("America/New_York", "America/Argentina/Buenos_Aires", "America/X_Buenos_Aires", "New York")
        assertEquals(listOf("New York", "America/New_York"), HostTimeZoneChoices.matches(WINTER, zones, " new　 YORK "))
        assertEquals(listOf("America/Argentina/Buenos_Aires", "America/X_Buenos_Aires"),
            HostTimeZoneChoices.suggestions(WINTER, zones, "Buenos  Aires", "", ""))
        assertEquals(2, HostTimeZoneChoices.matchCount(WINTER, zones, "Buenos  Aires"))
        assertEquals(listOf("New York", "America/New_York"), HostTimeZoneChoices.matches(WINTER, zones, "New_York"))
    }

    @Test fun `an empty query offers the host zone then the phone zone then zero offset`() {
        assertEquals(
            listOf("Asia/Tokyo", "Asia/Shanghai", "Etc/UTC"),
            HostTimeZoneChoices.suggestions(WINTER, ZONES, "", "Asia/Tokyo", "Asia/Shanghai"),
        )
    }

    @Test fun `a host already on the phone zone is not offered twice`() {
        assertEquals(
            listOf("Asia/Tokyo", "Etc/UTC"),
            HostTimeZoneChoices.suggestions(WINTER, ZONES, "", "Asia/Tokyo", "Asia/Tokyo"),
        )
    }

    @Test fun `an id the host does not list is never a suggestion`() {
        assertEquals(
            listOf("Etc/UTC"),
            HostTimeZoneChoices.suggestions(WINTER, ZONES, "", "Etc/GMT+9", "Europe/Paris"),
        )
    }

    @Test fun `whitespace is not a query`() {
        assertEquals(
            HostTimeZoneChoices.suggestions(WINTER, ZONES, "", "Asia/Tokyo", "Asia/Shanghai"),
            HostTimeZoneChoices.suggestions(WINTER, ZONES, "   ", "Asia/Tokyo", "Asia/Shanghai"),
        )
        assertEquals(0, HostTimeZoneChoices.matchCount(WINTER, ZONES, "   "))
    }

    @Test fun `an exact id outranks a city and a city outranks a mere match`() {
        val zones = listOf("Asia/Shanghai", "Asia/Shanghai_North", "Shanghai", "America/New_York_Shanghai")
        assertEquals(
            listOf("Shanghai", "Asia/Shanghai", "Asia/Shanghai_North", "America/New_York_Shanghai"),
            HostTimeZoneChoices.suggestions(WINTER, zones, "shanghai", "Etc/UTC", "Etc/UTC"),
        )
    }

    @Test fun `a city segment is searchable without the continent`() {
        assertEquals(
            listOf("Asia/Shanghai"),
            HostTimeZoneChoices.suggestions(WINTER, ZONES, "shang", "Etc/UTC", "Etc/UTC"),
        )
    }

    @Test fun `a continent query keeps the host ordering under an alphabetical sort`() {
        assertEquals(
            listOf("Africa/Abidjan", "Africa/Accra", "Africa/Addis_Ababa", "Africa/Algiers"),
            HostTimeZoneChoices.suggestions(WINTER, ZONES, "africa/a", "Etc/UTC", "Etc/UTC"),
        )
    }

    @Test fun `matches are capped but counted in full`() {
        val zones = (1..30).map { "Test/Zone%02d".format(java.util.Locale.ROOT, it) }
        val shown = HostTimeZoneChoices.suggestions(WINTER, zones, "Test/", "Etc/UTC", "Etc/UTC")
        assertEquals(HostTimeZoneChoices.limit, shown.size)
        assertEquals("Test/Zone01", shown.first())
        assertEquals(30, HostTimeZoneChoices.matchCount(WINTER, zones, "test/"))
    }

    @Test fun `a query that matches nothing yields nothing`() {
        assertEquals(emptyList<String>(), HostTimeZoneChoices.suggestions(WINTER, ZONES, "Mars/Olympus", "Etc/UTC", "Etc/UTC"))
        assertEquals(0, HostTimeZoneChoices.matchCount(WINTER, ZONES, "Mars/Olympus"))
    }

    @Test fun `offsets are labelled in hours and minutes`() {
        assertEquals("UTC+00:00", HostTimeZoneChoices.offsetLabel("Etc/UTC", WINTER))
        assertEquals("UTC+08:00", HostTimeZoneChoices.offsetLabel("Asia/Shanghai", WINTER))
        assertEquals("UTC+05:45", HostTimeZoneChoices.offsetLabel("Asia/Kathmandu", WINTER))
        assertEquals("UTC+14:00", HostTimeZoneChoices.offsetLabel("Pacific/Kiritimati", WINTER))
        assertEquals("UTC-03:00", HostTimeZoneChoices.offsetLabel("America/Sao_Paulo", WINTER))
    }

    @Test fun `a half hour offset keeps its sign`() {
        assertEquals("UTC-03:30", HostTimeZoneChoices.offsetLabel("America/St_Johns", WINTER))
    }

    @Test fun `an id this phone cannot resolve has no label`() {
        assertNull(HostTimeZoneChoices.offsetLabel("Mars/Olympus", WINTER))
        assertNull(HostTimeZoneChoices.offsetLabel("", WINTER))
    }

    @Test fun `every listed id lands in exactly one area group`() {
        val grouped = HostTimeZoneChoices.regions(ZONES)
        assertEquals(listOf("Africa", "America", "Asia", "Europe", "Pacific", "Etc"), grouped.map { it.area })
        assertEquals(ZONES.sorted(), grouped.flatMap { it.zones }.sorted())
    }

    @Test fun `the host ordering survives inside a group`() {
        assertEquals(
            listOf("Africa/Abidjan", "Africa/Accra", "Africa/Addis_Ababa", "Africa/Algiers"),
            HostTimeZoneChoices.regions(ZONES).first { it.area == "Africa" }.zones,
        )
    }

    @Test fun `an id without a known area is grouped instead of dropped`() {
        val grouped = HostTimeZoneChoices.regions(listOf("UTC", "Mars/Olympus", "Test/Zone01", "Asia/Tokyo"))
        assertEquals(listOf("Asia", HostTimeZoneChoices.otherArea), grouped.map { it.area })
        assertEquals(listOf("UTC", "Mars/Olympus", "Test/Zone01"), grouped.last().zones)
    }

    @Test fun `an area with no members is not a heading`() {
        assertEquals(emptyList<String>(), HostTimeZoneChoices.regions(emptyList<String>()).map { it.area })
        assertEquals(listOf("Etc"), HostTimeZoneChoices.regions(listOf("Etc/UTC")).map { it.area })
    }

    @Test fun `the picker lists every match while the field keeps its cap`() {
        val zones = (1..30).map { "Test/Zone%02d".format(java.util.Locale.ROOT, it) }
        assertEquals(30, HostTimeZoneChoices.matches(WINTER, zones, "test/").size)
        assertEquals(HostTimeZoneChoices.limit, HostTimeZoneChoices.suggestions(WINTER, zones, "test/", "Etc/UTC", "Etc/UTC").size)
    }

    @Test fun `the picker searches with the field ranking`() {
        val zones = listOf("Asia/Shanghai", "Shanghai", "America/New_York_Shanghai")
        assertEquals(listOf("Shanghai", "Asia/Shanghai", "America/New_York_Shanghai"), HostTimeZoneChoices.matches(WINTER, zones, "shanghai"))
    }

    @Test fun `a blank query is not a picker search`() {
        assertEquals(emptyList<String>(), HostTimeZoneChoices.matches(WINTER, ZONES, "   "))
    }
}
