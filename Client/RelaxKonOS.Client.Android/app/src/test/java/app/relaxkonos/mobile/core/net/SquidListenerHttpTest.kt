package app.relaxkonos.mobile.core.net

import com.sun.net.httpserver.HttpServer
import java.net.InetSocketAddress
import java.time.Instant
import kotlinx.coroutines.test.runTest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class SquidListenerHttpTest {
    private val target = SquidListenerTarget("A".repeat(64),"B".repeat(64),"C".repeat(64),3128,true)
    private val id = "12345678-1234-5678-1234-567812345678"
    private val expiry = Instant.now().plusSeconds(90).toString().removeSuffix("Z").substringBefore('.') +
        ".1234567+00:00"

    @Test fun nativeTargetRequiresExplicitActionAndFullObservation() {
        val payload = """{"service":"running","authentication":"undeclared","instanceRef":"${target.instance}",
            "revision":"${target.revision}","directives":{"summary":{"outcome":"complete"},"items":[
            {"providerId":"squid.native","origin":"native","resourceKey":"${target.key}","revision":"${target.revision}",
             "actions":[{"action":"edit","availability":"denied","reasonCode":"read_only"},
             {"action":"preview","availability":"allowed","reasonCode":null}],
             "value":{"order":1,"kind":"listener","category":"http_port","port":3128}}]}}"""
        assertEquals(target,SquidWire.nativeConfiguration(payload).target)
        listOf("complete" to "partial","allowed" to "denied","http_port" to "https_port","3128" to "80")
            .forEach { (from,to) -> assertTrue(runCatching { SquidWire.nativeConfiguration(payload.replace(from,to)) }.isFailure) }
    }

    @Test fun listenerRequiresUnchangedReviewAndBoundReceipt() {
        val review = SquidListenerReview(target,12345,expiry,"D".repeat(64))
        val report = JSONObject().put("review",SquidListenerWire.body(review)).put("outcome","accepted")
            .put("validationId","F".repeat(64)).toString()
        assertEquals(expiry,SquidListenerWire.report(report,review).review.expiresAt)
        assertFalse(review.copy(expiresAt=expiry.replace("+00:00","-01:00")).valid)
        for (bad in listOf(report.replace("12345","12346"),report.replace("3128","8080"),
            report.replace(expiry,expiry.replace("+00:00","+03:00")),
            report.replace(expiry,"2001-01-01T00:00:00+00:00"),report.replace("accepted","unavailable"))) {
            assertTrue(runCatching { SquidListenerWire.report(bad,review) }.isFailure)
        }
        val reply = """{"operationId":"$id","result":{"commit":"published","outcome":"verified"}}"""
        val candidate = reply.replace("verified","reconciledCandidate")
        val original = reply.replace("verified","reconciledOriginal").replace("published","restored")
        assertEquals("reconciledCandidate",SquidListenerWire.receipt(candidate,id).outcome)
        assertEquals("reconciledOriginal",SquidListenerWire.receipt(original,id).outcome)
        for (bad in listOf(candidate.replace("published","restored"),original.replace("restored","published"),
            reply.replace("published","unknown"),reply.replace("verified","compensated"),
            reply.replace(id,"eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee"))) {
            assertTrue(runCatching { SquidListenerWire.receipt(bad,id) }.isFailure)
        }
    }

    @Test fun fourPostsKeepTokensOutOfRoutesAndQueryWithoutReplay() = runTest {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1",0),0)
        val calls = mutableListOf<Triple<String,String,JSONObject>>()
        val token = "fake-squid-access-token"
        server.createContext("/") { e ->
            val path = e.requestURI.toString()
            val body = JSONObject(e.requestBody.readBytes().decodeToString())
            calls += Triple(e.requestMethod + " " + path,e.requestHeaders.getFirst("Authorization").orEmpty(),body)
            val reply = when (path.substringAfterLast('/')) {
                "preview" -> JSONObject().put("intent",body).put("previousPort",3128).put("running",true)
                    .put("expiresAt",expiry).put("reviewId","D".repeat(64))
                "validate" -> JSONObject().put("review",body).put("outcome","accepted")
                    .put("validationId",id.replace("-","").repeat(2))
                else -> JSONObject().put("operationId",id)
                    .put("result",JSONObject().put("commit","published").put("outcome","verified"))
            }.toString().toByteArray()
            e.responseHeaders.add("Cache-Control","no-store")
            e.sendResponseHeaders(200,reply.size.toLong())
            e.responseBody.use { it.write(reply) }
        }
        server.start()
        try {
            val api = RelaxKonApi("test","test")
            val url = "http://127.0.0.1:${server.address.port}"
            val review = (api.squidListenerPreview(url,token,target,12345) as ApiResult.Success).value
            val report = (api.squidListenerValidate(url,token,review) as ApiResult.Success).value
            assertEquals(id,report.operationId)
            val receipt = (api.squidListenerApply(url,token,report) as ApiResult.Success).value
            assertEquals(receipt,(api.squidListenerReceipt(url,token,id) as ApiResult.Success).value)
            assertEquals(listOf("preview","validate","apply","receipt").map { "POST /api/v1.0/gateway-proxy/squid/native/listener/$it" },
                calls.map { it.first })
            assertTrue(calls.all { it.second == "Bearer $token" && !it.third.toString().contains(token) })
            assertEquals(true,calls[2].third.get("confirmed"))
            assertEquals(id,calls[3].third.get("operationId"))
            assertEquals(1,calls[3].third.length())
        } finally { server.stop(0) }
    }
}
