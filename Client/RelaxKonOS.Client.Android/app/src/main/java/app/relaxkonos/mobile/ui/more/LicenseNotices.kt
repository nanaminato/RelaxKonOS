package app.relaxkonos.mobile.ui.more

import app.relaxkonos.mobile.core.foldSearchWidth

internal data class LicenseBlock(val text: String, val heading: Boolean = false)

internal data class LicenseNotice(val title: String, val blocks: List<LicenseBlock>) {
    private val searchable = (listOf(title) + blocks.map { it.text }).map { it.foldSearchWidth() }

    fun matches(terms: Collection<String>): Boolean = terms.all { term ->
        searchable.any { it.contains(term, ignoreCase = true) }
    }
}

/** Group the canonical notice by component, retaining every non-presentation paragraph. */
internal fun parseLicenseNotices(markdown: String): List<LicenseNotice> {
    val notices = mutableListOf<LicenseNotice>()
    var title = ""
    var blocks = mutableListOf<LicenseBlock>()
    var fenced = false
    val paragraph = StringBuilder()
    fun flushParagraph() {
        val raw = paragraph.toString().removeSuffix("\n")
        if (fenced) {
            if (raw.isNotEmpty()) blocks += LicenseBlock(raw)
        } else if (raw.isNotBlank()) {
            blocks += LicenseBlock(licenseDisplayText(raw.trim()))
        }
        paragraph.clear()
    }
    fun flushSection() {
        flushParagraph()
        if (title.isNotEmpty() || blocks.isNotEmpty()) notices += LicenseNotice(licenseDisplayText(title), blocks.toList())
        blocks = mutableListOf()
    }
    val lines = markdown.lines()
    var tableHeaders = emptyList<String>()
    for (line in lines) {
        when {
            line.startsWith("```") -> { flushParagraph(); fenced = !fenced }
            fenced -> paragraph.appendLine(line)
            line.startsWith("### ") && title.isEmpty() -> {
                flushSection()
                title = line.removePrefix("### ").trim()
                tableHeaders = emptyList()
            }
            line.startsWith("### ") -> {
                flushParagraph()
                blocks += LicenseBlock(licenseDisplayText(line.removePrefix("### ").trim()), heading = true)
            }
            line.startsWith("# ") || line.startsWith("## ") -> {
                flushSection()
                title = line.substringAfter(' ').trim()
                tableHeaders = emptyList()
            }
            line.trim() == "---" || line.isBlank() -> flushParagraph()
            line.startsWith("|") -> {
                flushParagraph()
                val cells = line.trim().trim('|').split('|').map { it.trim() }
                if (tableHeaders.isEmpty()) {
                    flushSection()
                    title = ""
                    tableHeaders = cells
                }
                else if (!cells.all { it.matches(Regex("[:\\s-]+")) }) {
                    notices += LicenseNotice(
                        licenseDisplayText(cells.first()),
                        cells.drop(1).mapIndexed { index, value ->
                            LicenseBlock(licenseDisplayText("${tableHeaders[index + 1]}：$value"))
                        },
                    )
                }
            }
            else -> paragraph.appendLine(line)
        }
    }
    flushSection()
    return notices
}

private fun licenseDisplayText(text: String): String = text
    .replace(Regex("\\[([^]]+)]\\(([^)]+)\\)"), "$1 ($2)")
    .replace("**", "").replace("`", "")
