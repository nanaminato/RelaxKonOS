package app.relaxkonos.mobile.core.net

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class DockerWireTest {
    @Test fun `project actions bind impact to the requested verb and name`() {
        val revision = "A".repeat(64)
        val ticket = "1234567890." + "B".repeat(64)
        val json = """{"projectName":"shop","action":"stop","revision":"$revision","reviewId":"$ticket","containers":2,"networks":1,"volumes":0}"""
        val review = DockerWire.actionReview(json, "shop", "stop")
        assertEquals(2, review.containers)
        assertFalse(review.toString().contains(ticket))
        assertEquals("/api/v1.0/docker/compose/projects/shop/stop/review", DockerRoutes.actionReview("shop", "stop"))
        assertEquals("/api/v1.0/docker/compose/projects/shop/stop/apply", DockerRoutes.actionApply("shop", "stop"))
        assertTrue(runCatching { DockerWire.actionReview(json, "shop", "delete") }.isFailure)
        assertTrue(runCatching { DockerWire.actionReview(json, "other", "stop") }.isFailure)
        assertTrue(runCatching { DockerWire.actionReview(json.replace(revision, "bad"), "shop", "stop") }.isFailure)
        assertTrue(runCatching { DockerRoutes.actionApply("shop", "../delete") }.isFailure)
    }

    @Test fun `parses current Docker resource contract without diagnostics`() {
        val status = DockerWire.status("""{"isAvailable":true,"problemCode":"","serverVersion":"27.3","operatingSystem":"linux","architecture":"x64"}""")
        assertEquals("/api/v1.0/docker/inventory/catalog", DockerRoutes.CATALOG)
        assertTrue(runCatching { DockerWire.catalog("""{"containers":[],"images":[],"volumes":[]}""") }.isFailure)
        val network = """{"id":"${"b".repeat(64)}","name":"demo","driver":"bridge","scope":"local"}"""
        assertTrue(runCatching {
            DockerWire.catalog("""{"containers":[],"images":[],"networks":[$network,$network],"volumes":[]}""")
        }.isFailure)
        val containers = DockerWire.catalog("""{"containers":[{"id":"${"a".repeat(64)}","names":"web","image":"nginx:alpine","state":"running","status":"Up 1m"}],"images":[],"networks":[],"volumes":[]}""").containers
        val operation = DockerWire.operation("""{"success":true,"problemCode":"","logLines":["web Started"],"logTruncated":false}""")

        assertTrue(status.available)
        assertEquals("27.3", status.serverVersion)
        assertEquals("web", containers.single().names)
        assertTrue(operation.success)
        assertEquals(listOf("web Started"), operation.logLines)
    }

    @Test fun `container operation result accepts its bounded log shape`() {
        val operation = DockerWire.operation("""{"success":false,"problemCode":"docker.operation_failed","logLines":["hidden"],"logTruncated":true}""")

        assertFalse(operation.success)
        assertEquals("docker.operation_failed", operation.problemCode)
        assertEquals(listOf("hidden"), operation.logLines)
        assertTrue(operation.logTruncated)
    }

    @Test fun `routes escape stack and container identities`() {
        assertEquals("/api/v1.0/docker/stacks/one+two/services", DockerRoutes.stackServices("one two"))
        val fullId = "b".repeat(64)
        assertEquals("/api/v1.0/docker/containers/$fullId/logs?tail=200", DockerRoutes.containerLogs(fullId, 200))
        for (bad in listOf("a/b", fullId.take(12), fullId.uppercase())) {
            assertTrue(runCatching { DockerRoutes.containerLogs(bad, 200) }.isFailure)
            assertTrue(runCatching { DockerResourceRoutes.stats(bad) }.isFailure)
            assertTrue(runCatching { DockerResourceRoutes.resource(DockerResourceKind.Networks, bad) }.isFailure)
        }
    }
}
