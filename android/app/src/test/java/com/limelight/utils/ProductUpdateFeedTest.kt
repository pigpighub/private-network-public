package com.limelight.utils

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class ProductUpdateFeedTest {
    @Test
    fun `preserves the independent display version and Android version code`() {
        val result = UpdateMetadataClient.parseProductFeed(feed().toString(), PUBLIC_PACKAGE)!!

        assertEquals("1.0.0-beta.2", result.version)
        assertEquals(121517003, result.versionCode)
        assertEquals("Product release", result.releaseNotes)
        assertEquals("Moonlight-VPlus-1.0.0-beta.2.apk", result.apkName)
        assertEquals(listOf(APK_URL), result.downloadUrls)
        assertEquals(DIGEST, result.expectedSha256)
    }

    @Test
    fun `requires matching package and numeric metadata`() {
        assertNull(UpdateMetadataClient.parseProductFeed(feed().toString(), "com.limelight.vplus_debug"))
        assertNull(parse(feed().put("schema", "1")))
        assertNull(parse(feed().put("versionCode", "121517003")))
        assertNull(parse(feed().put("versionCode", 2_100_000_001)))
        assertNull(parse(feed().put("versionName", "latest")))
        assertNull(parse(feed().put("sha256", "invalid")))
    }

    @Test
    fun `requires a directly named APK on the product host`() {
        assertNull(parse(feed().put("url", APK_URL.replace("https:", "http:"))))
        assertNull(parse(feed().put("url", APK_URL.replace("github.com", "github.com.example.com"))))
        assertNull(parse(feed().put("url", APK_URL.replace("github.com", "github.com:444"))))
        assertNull(parse(feed().put("url", APK_URL.replace(".apk", "%2Fother.apk"))))
    }

    private fun parse(feed: JSONObject) =
        UpdateMetadataClient.parseProductFeed(feed.toString(), PUBLIC_PACKAGE)

    private fun feed() = JSONObject()
        .put("schema", 1)
        .put("packageName", PUBLIC_PACKAGE)
        .put("versionName", "1.0.0-beta.2")
        .put("versionCode", 121517003)
        .put("url", APK_URL)
        .put("sha256", DIGEST)
        .put("notes", "Product release")

    private companion object {
        const val PUBLIC_PACKAGE = "com.limelight.privatenet.community"
        const val APK_URL = "https://github.com/pigpighub/private-network-public/releases/download/v1.0.0-beta.2/Moonlight-VPlus-1.0.0-beta.2.apk"
        val DIGEST = "a".repeat(64)
    }
}
