package app.relaxkonos.mobile.core.net

// Structural test data only. Server authentication requires a real encrypted bundle.
fun descriptorFixture(id: String, bundle: String): String = """
    {"Manifest":{"Domain":"application-deployments.descriptor.$id","BundleId":"$bundle",
    "HostId":"79c16265-68cc-4ae6-8694-43f0646c5ca1","SubjectId":"23ca9c43-34cd-4493-8df1-94381f2cc827",
    "CreatedAtUtc":"2026-10-01T00:00:00+00:00","KeyFingerprint":"${"A".repeat(64)}","PayloadDigest":"${"B".repeat(64)}",
    "RevocationWatermark":0,"SchemaVersion":1},"Nonce":"AAAAAAAAAAAAAAAA","Tag":"AAAAAAAAAAAAAAAAAAAAAA==","Ciphertext":"AQ=="}
""".trimIndent()
