package app.relaxkonos.mobile.ui.manage.operations

import app.relaxkonos.mobile.core.net.InstallationStage
import app.relaxkonos.mobile.core.net.InstallationState
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class InstallationStageDetailTest {
    @Test fun equivalentStagesAreHiddenRegardlessOfTranslation() {
        assertFalse(InstallationStage.Queued.addsDetailTo(InstallationState.Queued))
        assertFalse(InstallationStage.Completed.addsDetailTo(InstallationState.Succeeded))
        assertFalse(InstallationStage.Failed.addsDetailTo(InstallationState.Failed))
        assertFalse(InstallationStage.Cancelled.addsDetailTo(InstallationState.Cancelled))
        assertFalse(InstallationStage.Interrupted.addsDetailTo(InstallationState.Interrupted))
    }

    @Test fun distinctStepsAndUnverifiedStagesRemainVisible() {
        for (stage in InstallationStage.entries) {
            assertTrue(stage.addsDetailTo(InstallationState.Running))
            assertTrue(stage.addsDetailTo(null))
        }
        assertTrue(InstallationStage.Verifying.addsDetailTo(InstallationState.Failed))
        assertTrue(InstallationStage.RollingBack.addsDetailTo(InstallationState.Interrupted))
    }
}
