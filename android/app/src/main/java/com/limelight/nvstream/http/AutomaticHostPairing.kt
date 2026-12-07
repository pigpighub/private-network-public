package com.limelight.nvstream.http

import android.util.Base64
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL
import java.nio.charset.StandardCharsets
import java.security.SecureRandom
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.HttpsURLConnection
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager

/** Submits the generated pairing PIN to a host reachable through the user's local overlay. */
internal object AutomaticHostPairing {
    const val PREFS = "easytier_preferences"
    const val USERNAME = "auto_pair_username"
    const val PASSWORD = "auto_pair_password"

    fun isOverlayAddress(address: String) = address.startsWith("127.77.")

    internal fun fingerprint(certificate: X509Certificate): String =
            MessageDigest.getInstance("SHA-256").digest(certificate.encoded)
                    .joinToString("") { "%02x".format(it.toInt() and 255) }

    private fun tls(expectedCertificate: String?) = SSLContext.getInstance("TLS").apply {
        init(null, arrayOf(object : X509TrustManager {
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
            override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) = Unit
            override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) {
                if (expectedCertificate != null && chain.firstOrNull()?.let(::fingerprint) != expectedCertificate) {
                    throw CertificateException("Sunshine certificate differs from the bound host")
                }
            }
        }), SecureRandom())
    }.socketFactory

    private fun request(url: String, payload: JSONObject?, authorization: String, cookie: String?,
                        expectedCertificate: String?): Pair<Int, Pair<String, String?>> {
        val connection = URL(url).openConnection(java.net.Proxy.NO_PROXY) as HttpURLConnection
        if (connection is HttpsURLConnection) {
            connection.sslSocketFactory = tls(expectedCertificate)
            connection.hostnameVerifier = javax.net.ssl.HostnameVerifier { _, _ -> true }
        }
        connection.connectTimeout = 2500
        connection.instanceFollowRedirects = false
        connection.readTimeout = if (payload == null) 3000 else 10000
        if (payload != null) {
            connection.requestMethod = "POST"
            connection.doOutput = true
            connection.setRequestProperty("Content-Type", "application/json")
        }
        connection.setRequestProperty("Authorization", authorization)
        if (cookie != null) connection.setRequestProperty("Cookie", cookie)
        try {
            if (payload != null) connection.outputStream.use {
                it.write(payload.toString().toByteArray(StandardCharsets.UTF_8))
            }
            val status = connection.responseCode
            val body = (if (status in 200..299) connection.inputStream else connection.errorStream)
                ?.bufferedReader()?.use { it.readText() } ?: ""
            return status to (body to connection.getHeaderField("Set-Cookie"))
        } finally { connection.disconnect() }
    }

    fun submit(host: String, basePort: Int, username: String, password: String, pin: String, name: String,
               expectedCertificate: String?, requestName: String): Boolean {
        require(isOverlayAddress(host) && basePort in 1..65534)
        val base = "https://$host:${basePort + 1}"
        val auth = "Basic " + Base64.encodeToString("$username:$password".toByteArray(StandardCharsets.UTF_8), Base64.NO_WRAP)
        val body = JSONObject().put("pin", pin).put("name", name)
        val deadline = System.nanoTime() + 25_000_000_000L
        var useLegacy = false
        var cookie: String? = null
        while (!Thread.currentThread().isInterrupted && System.nanoTime() < deadline) {
            try {
                if (!useLegacy) {
                    val pending = request("$base/api/pin", null, auth, null, expectedCertificate)
                    if (pending.first == 401 || pending.first == 403) return false
                    if (pending.first == 404 || pending.first == 405 || pending.first == 444) {
                        useLegacy = true
                        val credentials = JSONObject().put("username", username).put("password", password)
                        val login = request("$base/api/login", credentials, auth, null, expectedCertificate)
                        if (login.first in 200..299) cookie = login.second.second?.substringBefore(';')
                    } else if (pending.first in 200..299) {
                        val requests = JSONObject(pending.second.first).optJSONArray("pairings") ?: return false
                        for (index in 0 until requests.length()) {
                            val item = requests.optJSONObject(index) ?: continue
                            if (item.optString("name") != requestName) continue
                            val pairingId = item.optString("id")
                            if (!pairingId.matches(Regex("[0-9a-fA-F]{32}"))) return false
                            body.put("pairing_id", pairingId)
                            break
                        }
                    }
                }
                if (useLegacy || body.has("pairing_id")) {
                    val response = request("$base/api/pin", body, auth, cookie, expectedCertificate)
                    if (response.first in 200..299 && JSONObject(response.second.first).optBoolean("status")) return true
                    if (response.first == 401 || response.first == 403 || !useLegacy) return false
                }
            } catch (_: Exception) { }
            try { Thread.sleep(350) } catch (_: InterruptedException) { Thread.currentThread().interrupt(); return false }
        }
        return false
    }
}
