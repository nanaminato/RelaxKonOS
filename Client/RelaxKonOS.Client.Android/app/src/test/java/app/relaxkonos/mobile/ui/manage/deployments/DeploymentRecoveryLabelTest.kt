package app.relaxkonos.mobile.ui.manage.deployments

import app.relaxkonos.mobile.R
import org.junit.Assert.assertEquals
import org.junit.Test

class DeploymentRecoveryLabelTest {
    @Test fun recoveryOutcomeIsIndependentOfDeploymentFailure() {
        assertEquals(R.string.deployments_restored, deploymentRecoveryLabel("application-deployment.previous_instance_restored"))
        assertEquals(R.string.deployments_candidate_unverified, deploymentRecoveryLabel("application-deployment.candidate_unverified"))
        assertEquals(R.string.deployments_retained_unknown, deploymentRecoveryLabel("application-deployment.retained_outcome_unknown"))
        assertEquals(R.string.deployments_recovery, deploymentRecoveryLabel("unrecognized"))
    }
}
