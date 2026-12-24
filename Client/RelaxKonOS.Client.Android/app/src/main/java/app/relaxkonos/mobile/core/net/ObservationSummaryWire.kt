package app.relaxkonos.mobile.core.net

import org.json.JSONObject

internal object ObservationSummaryWire {
    private val identifier = Regex("[A-Za-z0-9_.-]{1,128}")
    private fun JSONObject.id(field: String) = (get(field) as String).also { require(it.matches(identifier)) }
    private fun JSONObject.rows(field: String) = getJSONArray(field).let { a -> List(a.length()) { a.getJSONObject(it) } }

    fun coverage(summary: JSONObject): String {
        val sources = summary.rows("sources")
        val names = mutableSetOf<String>()
        var successful = false
        var failed = false
        var clean = true
        require(sources.isNotEmpty())
        for (source in sources) {
            val name = source.id("sourceId")
            require(names.add(name))
            val issues = source.rows("issues")
            for (issue in issues) {
                require(issue.id("sourceId") == name && issue.get("retryable") is Boolean)
                issue.id("code")
            }
            val status = source.id("status")
            require(status == "succeeded" || issues.isNotEmpty())
            when (status) {
                "succeeded" -> successful = true
                "failed" -> failed = true
                "unsupported" -> Unit
                else -> error("Unknown observation status")
            }
            if (issues.isNotEmpty()) clean = false
        }
        val outcome = when {
            clean -> "complete"
            successful -> "partial"
            failed -> "unavailable"
            else -> "unsupported"
        }
        require(summary.id("outcome") == outcome)
        return outcome
    }
}
