package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.time.Instant
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class TailscaleHttpTest {
    private val id = "11111111-1111-1111-1111-111111111111"
    private val token = "test-only-access-token"
    private val reviewId = "F".repeat(64)
    private val root = "/api/v1.0/tailscale"

    @Test fun `invalid routes never become a URL`() {
        for (path in listOf(token,"//wrong.example/path","https://wrong.example/path")) {
            val failure = runCatching { RelaxKonHttpTransport.openConnection("http://127.0.0.1",path,"POST",token) }.exceptionOrNull()
            assertTrue(failure is IllegalArgumentException && !failure.message.orEmpty().contains(token))
        }
    }

    @Test fun `six posts send bearer only in headers and bind plans and recovery reviews`() = runTest {
        val requests = mutableListOf<Triple<String,String,String>>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1",0),0)
        server.createContext("/") { e ->
            val path = e.requestURI.toString()
            val body = e.requestBody.readBytes().decodeToString()
            requests += Triple(e.requestMethod + " " + path, e.requestHeaders.getFirst("Authorization").orEmpty(),body)
            val login = "/login/" in path
            val response = if (path.endsWith("/operations")) {
                JSONObject().put("request",JSONObject(body)).put("reviewId",reviewId)
                    .put("before",if (login) "needsLogin" else "offline").put("previousPreferences",JSONObject.NULL)
                    .put("expiresAt","2030-10-29T12:00:00.1234567Z").toString()
            } else {
                JSONObject().put("operationId",id).put("state","unknown").put("closed",path.endsWith("/close"))
                    .also { if (!login) it.put("action","connect") }.toString()
            }.toByteArray()
            e.sendResponseHeaders(200,response.size.toLong())
            e.responseBody.use { it.write(response) }
        }
        server.start()
        try {
            val api = RelaxKonApi("test","test")
            val url = "http://127.0.0.1:${server.address.port}"
            for (login in listOf(false,true)) {
                val request = TailscalePlanRequest(id,"A".repeat(64),"B".repeat(64),if (login) "login" else "connect")
                val preview = if (login) api.prepareTailscaleLogin(url,token,request) else api.prepareTailscale(url,token,request)
                val plan = (preview as ApiResult.Success).value
                assertEquals(request,plan.request)
                assertEquals(Instant.parse("2030-10-29T12:00:00.1234567Z"),plan.expiresAt)
                if (login) {
                    assertTrue(api.executeTailscaleLogin(url,token,plan) is ApiResult.Success)
                    assertTrue((api.closeTailscaleLogin(url,token,id,reviewId) as ApiResult.Success).value.closed)
                } else {
                    assertTrue(api.executeTailscale(url,token,plan) is ApiResult.Success)
                    assertTrue((api.closeTailscale(url,token,id,reviewId) as ApiResult.Success).value.closed)
                }
                val path = if (login) "$root/login/operations" else "$root/operations"
                val batch = requests.takeLast(3)
                assertEquals(listOf("POST $path","POST $path/$id/execute","POST $path/$id/recovery/close"),batch.map { it.first })
                val execution = JSONObject(batch[1].third)
                assertTrue(execution.getBoolean("confirmed"))
                assertEquals(plan,TailscaleWire.plan(execution.getJSONObject("plan").toString()))
                val close = JSONObject(batch[2].third)
                assertEquals(reviewId,close.getString("reviewId"))
                assertTrue(close.getBoolean("confirmed") && !close.has("expectedRevision"))
            }
            assertEquals(6,requests.size)
            assertTrue(requests.all { it.second == "Bearer $token" && token !in it.first && token !in it.third })
        } finally { server.stop(0) }
    }

    @Test fun `challenge requires no-store and no-referrer`() = runTest {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1",0),0)
        var attempt = 0
        server.createContext("$root/login/operations/$id/challenge") { e ->
            val response = """{"operationId":"$id","authenticationUrl":"https://login.tailscale.com/a/0123456789abcdef","expiresAt":"2030-01-01T00:00:00Z"}""".toByteArray()
            if (attempt != 0) e.responseHeaders.add("Cache-Control","no-store")
            if (attempt != 1) e.responseHeaders.add("Referrer-Policy","no-referrer")
            attempt++
            e.sendResponseHeaders(200,response.size.toLong())
            e.responseBody.use { it.write(response) }
        }
        server.start()
        try {
            val url = "http://127.0.0.1:${server.address.port}"
            val api = RelaxKonApi("test","test")
            repeat(2) { assertTrue(api.tailscaleLoginChallenge(url,token,id) is ApiResult.Transport) }
            assertTrue(api.tailscaleLoginChallenge(url,token,id) is ApiResult.Success)
        } finally { server.stop(0) }
    }
}
