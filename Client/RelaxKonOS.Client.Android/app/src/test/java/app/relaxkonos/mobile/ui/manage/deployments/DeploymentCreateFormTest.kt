package app.relaxkonos.mobile.ui.manage.deployments

import app.relaxkonos.mobile.core.net.DeploymentTemplate
import org.junit.Assert.*
import org.junit.Test

class DeploymentCreateFormTest {
    private val image = DeploymentTemplate("image", "Image", null, false, true, false, 8080)
    private val python = DeploymentTemplate("pythonProject", "Python", "python:3.13-slim", true, false, false, 8000)

    @Test fun `definition skips artifact but validates runtime and configuration`() {
        for (template in listOf(image, python)) {
            val form = DeploymentCreateForm(listOf(template))
            form.name = "sample"
            form.chooseDeployment(false)
            assertEquals(6, form.stepCount)
            assertTrue(form.next())
            assertEquals(2, form.step)
            assertEquals(2, form.stepNumber)
            form.chooseDeployment(true)
            assertFalse(form.deployNow)
            assertEquals(2, form.firstProblemStep())
            form.hostPort = "18080"
            form.volumes = "bad"
            assertEquals(3, form.firstProblemStep())
            form.volumes = ""
            assertNull(form.firstProblemStep())
            form.back()
            assertEquals(0, form.step)
            form.chooseDeployment(true)
            assertEquals(7, form.stepCount)
            assertTrue(form.next())
            assertEquals(1, form.firstProblemStep())
            assertFalse(form.next())
        }
    }

    @Test fun launchArgumentsMatchForImagesAndArchives() {
        for (template in listOf(image, python)) {
            val form = DeploymentCreateForm(listOf(template))
            form.image = " nginx:1.27 "
            form.archiveName = "example.zip"
            form.programEntry = "app.py"
            assertTrue(form.launchArguments.isEmpty())
            form.arguments = " exact \r\n\r\nlast\n"
            assertNull(form.problemAt(1))
            val args = if (form.isArchive) form.archiveDefinition().arguments else form.imageSource().arguments
            assertEquals(listOf(" exact ", "", "last", ""), args)
            for (invalid in listOf("a".repeat(4097), "\n".repeat(64), "a\tb")) {
                form.arguments = invalid
                assertEquals("arguments", form.problemAt(1))
            }
        }
    }

    @Test fun `raw invalid input and unadded secrets require discard confirmation`() {
        val form = DeploymentCreateForm(listOf(image, python))
        assertFalse(form.dirty)
        form.goTo(3)
        assertFalse(form.dirty)
        form.port = "invalid"
        assertTrue(form.dirty)
        form.port = "8080"
        assertFalse(form.dirty)
        form.configurationValue = "unadded-secret"
        assertTrue(form.dirty)
        form.configurationValue = ""
        form.configurationSecret = true
        assertTrue(form.dirty)
        form.configurationSecret = false
        assertFalse(form.dirty)
    }

    @Test fun `source archive and configuration changes are included in draft differences`() {
        val form = DeploymentCreateForm(listOf(image, python))
        form.selectSource("pythonProject")
        assertTrue(form.dirty)
        form.selectSource("image")
        assertFalse(form.dirty)
        form.archiveName = "app.zip"
        assertTrue(form.dirty)
        form.archiveName = ""
        form.configurationName = "KEY"; form.configurationValue = "value"
        form.addConfiguration()
        assertTrue(form.dirty)
        form.configuration.clear()
        assertFalse(form.dirty)
    }

    @Test fun `wizard validates each step before advancing and submits the same definition fields`() {
        val form = DeploymentCreateForm(listOf(image, python))
        assertFalse(form.next())
        form.name = "website"
        assertTrue(form.next())
        form.image = "nginx"
        assertFalse(form.next())
        form.image = "nginx:1.27"
        assertTrue(form.next())
        assertFalse(form.next()) // HTTP readiness needs a published host port.
        form.hostPort = "18080"
        assertTrue(form.next())
        form.volumes = "data:/var/lib/data:ro"
        form.cpuCores = "1.5"
        form.memoryMegabytes = "512"
        form.pidsLimit = "100"
        assertTrue(form.next())
        form.siteId = "site42"
        assertTrue(form.next())
        val definition = form.imageDefinition()
        assertEquals(18080, definition.hostPort)
        assertEquals("site42", definition.siteId)
        assertEquals(1.5, definition.limits?.cpuCores)
        assertEquals(512L * 1024 * 1024, definition.limits?.memoryBytes)
        assertEquals("/var/lib/data", definition.volumes.single().containerPath)
        assertTrue(definition.volumes.single().readOnly)
    }

    @Test fun `archive choice and worker readiness stay on the source selected for submission`() {
        val form = DeploymentCreateForm(listOf(image, python))
        form.name = "worker"
        form.selectSource("pythonProject")
        form.selectWorkload("worker")
        assertEquals("process", form.readiness)
        assertTrue(form.next())
        form.programEntry = "worker.main"
        assertEquals("archive", form.problemAt(1))
        form.archiveName = "worker.zip"
        form.arguments = "--workers\n2"
        assertTrue(form.next())
        assertTrue(form.next()) // A process worker does not require a host port.
        val definition = form.archiveDefinition()
        assertNull(definition.healthCheckPath)
        assertEquals(listOf("--workers", "2"), definition.arguments)
    }
}
