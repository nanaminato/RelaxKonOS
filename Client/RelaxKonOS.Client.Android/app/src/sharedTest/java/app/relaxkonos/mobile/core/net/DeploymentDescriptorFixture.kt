package app.relaxkonos.mobile.core.net

// Structural test data only. Server authentication requires a real encrypted bundle.
fun descriptorFixture(id: String, bundle: String): String =
    definitionFixture("application-deployments.descriptor.$id", bundle)

fun guardianFixture() = definitionFixture("guardian.workload").encodeToByteArray()
fun subscriptionFixture() = definitionFixture("mihomo.subscription").encodeToByteArray()

fun definitionFixture(domain: String, bundle: String = "9d15e8aa-fae2-4e59-84fa-e6ca15829b77"): String = """
    {"Manifest":{"Domain":"$domain","BundleId":"$bundle",
    "HostId":"79c16265-68cc-4ae6-8694-43f0646c5ca1","SubjectId":"23ca9c43-34cd-4493-8df1-94381f2cc827",
    "CreatedAtUtc":"2026-10-01T00:00:00+00:00","KeyFingerprint":"${"A".repeat(64)}","PayloadDigest":"${"B".repeat(64)}",
    "RevocationWatermark":0,"SchemaVersion":1},"Nonce":"AAAAAAAAAAAAAAAA","Tag":"AAAAAAAAAAAAAAAAAAAAAA==","Ciphertext":"AQ=="}
""".trimIndent()
