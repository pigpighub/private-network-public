package com.limelight.utils.easytier

import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject
import java.io.IOException
import java.util.concurrent.TimeUnit

internal object PrivateNetworkAccountClient {
    private fun endpoint(server: String): HttpUrl {
        val url = server.trim().toHttpUrlOrNull() ?: throw IOException("Invalid server address")
        if (!url.isHttps || url.username.isNotEmpty() || url.password.isNotEmpty() ||
            url.query != null || url.fragment != null || url.encodedPath != "/") {
            throw IOException("Enter the server HTTPS origin")
        }
        return url
    }
    private val jsonType = "application/json".toMediaType()
    private val http = OkHttpClient.Builder()
            .callTimeout(12, TimeUnit.SECONDS)
            .followRedirects(false)
            .build()

    data class Session(
            val username: String, val token: String, val server: String, val config: EasyTierConfigUiState,
            val assistToml: String?
    )
    data class Host(val id: String, val name: String, val meshName: String, val certificateSha256: String)
    class InvalidCredentials : IOException()

    fun signIn(server: String, username: String, password: String): Session {
        val origin = endpoint(server)
        val body = JSONObject().put("username", username).put("password", password)
        val request = Request.Builder().url(origin.newBuilder().addPathSegments("join/api/v1/session").build()).post(body.toString().toRequestBody(jsonType)).build()
        return http.newCall(request).execute().use { response ->
            if (response.code == 401) throw InvalidCredentials()
            if (!response.isSuccessful) throw IOException("Account service returned ${response.code}")
            val session = JSONObject(response.body?.string() ?: throw IOException("Empty account response"))
            val token = session.getString("token")
            val profile = session.getJSONObject("profile")
            val parsed = EasyTierTomlCodec.parseConfig(profile.getString("toml"))
            if (token.isBlank() || parsed.networkName.isBlank() || parsed.networkSecret.isBlank() || parsed.peers.isBlank()) {
                throw IOException("Incomplete account profile")
            }
            Session(profile.getString("username"), token, origin.toString(), parsed.copy(
                    listeners = "tcp://0.0.0.0:0\nudp://0.0.0.0:0",
                    relayForeignRpcOnly = true
            ), profile.optString("assist_toml", "").takeIf { it.isNotBlank() })
        }
    }

    fun signOut(server: String, token: String) {
        val request = Request.Builder().url(endpoint(server).newBuilder().addPathSegments("join/api/v1/session").build()).header("Authorization", "Bearer $token").delete().build()
        http.newCall(request).execute().close()
    }

    fun hosts(server: String, token: String): List<Host> {
        val request = Request.Builder().url(endpoint(server).newBuilder().addPathSegments("join/api/v1/hosts").build())
                .header("Authorization", "Bearer $token").build()
        return http.newCall(request).execute().use { response ->
            if (!response.isSuccessful) throw IOException("Host registry returned ${response.code}")
            val root = JSONObject(response.body?.string() ?: throw IOException("Empty host registry response"))
            val hosts = root.getJSONArray("hosts")
            List(hosts.length()) { index ->
                val row = hosts.getJSONObject(index)
                Host(row.getString("host_id"), row.getString("name"), row.getString("mesh_name"),
                        row.getString("certificate_sha256"))
            }
        }
    }
}
