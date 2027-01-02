package app.relaxkonos.mobile.core.net

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class LoginIdentityTest {
    private val payload = """
        {"server":{},"executionEligibility":{"available":true,"privilegedFilesAvailable":true},
         "user":{"id":"AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA","username":"review"},
         "workspace":{"id":"BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB","name":"review"},
         "device":{"id":"CCCCCCCC-CCCC-CCCC-CCCC-CCCCCCCCCCCC"},
         "assignedRole":"controller","tokens":{"accessToken":"synthetic","refreshToken":"synthetic"}}
    """.trimIndent()

    @Test fun canonicalIdentitySurvivesCaseDifferences() {
        val login = (parseLogin(payload) as ApiResult.Success).value
        assertEquals("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", login.userId)
        assertEquals("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", login.workspaceId)
        assertEquals("cccccccc-cccc-cccc-cccc-cccccccccccc", login.deviceId)
    }

    @Test fun cannotRecoverWithAmbiguousOwner() {
        for (scope in listOf("user", "workspace", "device")) {
            for (id in listOf(null, "1-2-3-4-5", "invalid", "00000000-0000-0000-0000-000000000000")) {
                val json = JSONObject(payload)
                json.getJSONObject(scope).put("id", id)
                assertTrue(parseLogin(json.toString()) is ApiResult.Transport)
            }
        }
    }
}
