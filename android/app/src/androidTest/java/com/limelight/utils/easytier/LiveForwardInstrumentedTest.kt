package com.limelight.utils.easytier

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.easytier.jni.EasyTierJNI
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assert.assertSame
import org.junit.Test
import org.junit.runner.RunWith
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket

/** Exercises the real native bridge in the isolated test app, without another VPN. */
@RunWith(AndroidJUnit4::class)
class LiveForwardInstrumentedTest {
    @Test fun addForwardKeepsTheExistingInstanceAlive() {
        val config = """
            instance_name = "PunchTest"
            hostname = "punch-test"
            ipv4 = "10.250.250.7/24"
            dhcp = false
            listeners = []
            rpc_portal = "127.0.0.1:0"
            [network_identity]
            network_name = "isolated-punch-test"
            network_secret = "isolated-punch-test"
            [flags]
            no_tun = true
        """.trimIndent()
        val port = ServerSocket(0).use { it.localPort }
        val rules = JSONArray().put(JSONObject()
            .put("proto", "tcp")
            .put("bind_addr", "127.95.0.1:$port")
            .put("dst_addr", "10.250.250.8:$port"))
        assertEquals(0, EasyTierJNI.runNetworkInstance(config))
        try {
            var result = -1
            repeat(40) {
                if (result != 0) {
                    result = EasyTierJNI.addPortForwards("PunchTest", rules.toString())
                    if (result != 0) Thread.sleep(250)
                }
            }
            assertEquals("Adding a forward should succeed", 0, result)
            val running = JSONObject(EasyTierJNI.collectNetworkInfos()).getJSONObject("map")
            assertTrue("The original instance must remain running", running.has("PunchTest"))
            Socket().use { it.connect(InetSocketAddress("127.95.0.1", port), 3000) }
        } finally {
            EasyTierJNI.stopAllInstances()
        }
    }

    @Test fun identicalConfigurationReusesTheRunningNetwork() {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val config = EasyTierTomlCodec.build(EasyTierConfigUiState(
            networkName = "isolated-runtime-test", networkSecret = "isolated-runtime-test",
            listeners = "", peers = ""
        ))
        val full = LocalPeerForwarding.appendToConfig(config, emptyMap())
        val original = EasyTierRuntime.configure(context, full)
        original.start()
        try {
            assertTrue(original.running)
            assertSame(original, EasyTierRuntime.configure(context, full))
            assertTrue("Reusing the configuration must leave the instance running", original.running)
        } finally {
            EasyTierRuntime.stop()
        }
    }
}
