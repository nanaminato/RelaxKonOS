package app.relaxkonos.mobile.core.net

import org.junit.Assert.*
import org.junit.Test

class DatabaseWireTest {
    private val engine = DatabaseEngine.PostgreSql
    private val ref = "A".repeat(128)
    private val connection = "B".repeat(128)
    private val credential = "4068ca06-7223-4015-8386-21645b13438d"

    private fun action(name: String) =
        """{"action":"database.$name","availability":"allowed","reasonCode":null}"""
    private val item = """{"instanceRef":"$ref","engine":"postgreSql","revision":"${ref.take(64)}",
        "displayName":"main","source":"nativeService","serviceState":"running","version":null,
        "credentialState":"available","credentialRef":"$credential","connectionState":"notTested",
        "maintenanceEvidence":"verified","backupState":"none","testConnection":${action("testConnection")},
        "observeObjects":${action("observeObjects")},"maintenance":${action("maintenance")}}"""
    private fun partial(items: String, suffix: String = "") = """{
        "summary":{"observedAtUtc":"2026-01-01T00:00:00Z","outcome":"partial",
        "sources":[{"sourceId":"database.postgresql$suffix","status":"succeeded",
        "issues":[{"sourceId":"database.postgresql$suffix","retryable":true,"code":"database.incomplete"}]}]},
        "items":[$items]}"""
    private fun parse(body: String) = DatabaseWire.instances(engine, body)

    @Test fun incompleteInventoryIsNeverUpgradedToComplete() {
        assertEquals("partial", parse(partial("")).outcome)
        assertTrue(parse(partial(item)).rows.single().canTest)
        for (invalid in listOf(partial("$item,$item"), partial(item, ".objects"),
            partial(item).replace("partial", "complete"), partial(item).replace("postgreSql", "mySql"),
            partial(item).replace("nativeService", "container"), partial(item).replace("available", "missing"),
            partial(item).replace("credentialRef", "secret"), partial(item).replace(credential, "bad"))) {
            assertThrows(Exception::class.java) { parse(invalid) }
        }
    }

    @Test fun containerHintsRequireMatchingSuccessfulSourceAndNoCapabilities() {
        val hint = item.replace("nativeService", "container").replace("available", "missing")
            .replace("\"$credential\"", "null").replace("verified", "none")
            .replace("allowed", "denied").replace("reasonCode\":null", "reasonCode\":\"database.externalInstance\"")
        val source = """{"sourceId":"database.postgresql.containers","status":"succeeded","issues":[]}"""
        val body = partial(hint).replace("]}]}", "]},$source]}")
        val result = parse(body)
        assertEquals("partial", result.outcome)
        assertFalse(result.rows.single().canTest)
        assertFalse(result.rows.single().canObserve)
        assertEquals("container", DatabaseWire.instances(DatabaseEngine.MySql, body.replace("postgresql", "mysql")
            .replace("postgreSql", "mySql")).rows.single().source)
        val failure = source.replace("succeeded", "failed").replace("[]",
            """[{"sourceId":"database.postgresql.containers","retryable":true,"code":"database.containerSourceUnavailable"}]""")
        assertEquals("partial", parse(body.replace(source, failure).replace(hint, "")).outcome)
        for (bad in listOf(partial(hint), body.replace(source, failure), body.replace(".containers", ".objects"),
            body.replace("missing", "available"), body.replace("notTested", "verified"), body.replace("none", "scheduled"))) {
            assertThrows(Exception::class.java) { parse(bad) }
        }
    }

    @Test fun onlyAcceptsObjectsBoundToThisVerifiedConnection() {
        val instance = parse(partial(item)).rows.single()
        val ids = """"instanceRef":"$ref","connectionRef":"$connection""""
        val raw = """{$ids,"identityVerified":true,"state":"verified","serverVersion":"16"}"""
        val verified = DatabaseWire.probe(instance, raw).connection!!
        assertThrows(Exception::class.java) { DatabaseWire.probe(instance, raw.replace("true", "false")) }
        assertThrows(Exception::class.java) { DatabaseWire.probe(instance, raw.replace(ref, connection)) }
        val table = """{"objectRef":"${ref.take(64)}","name":"t","kind":"table","owner":null}"""
        val reply = """{$ids,"objects":${partial(table, ".objects")}}"""
        assertEquals("t", DatabaseWire.objects(verified, reply).rows.single().name)
        for (invalid in listOf(reply.replace(ref, connection), reply.replace(connection, ref),
            reply.replace(".objects", ""), reply.replace(table, "$table,$table"))) {
            assertThrows(Exception::class.java) { DatabaseWire.objects(verified, invalid) }
        }
    }
}
