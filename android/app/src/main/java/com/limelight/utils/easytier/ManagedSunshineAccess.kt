package com.limelight.utils.easytier

import android.content.Context
import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

internal object ManagedSunshineAccess {
    private const val PREFS = "easytier_preferences"
    private const val TOKEN = "private_network_account_token"
    internal const val SERVER = "private_network_server"
    private const val ACCOUNT = "private_network_account"
    private const val SECRET = "managed_sunshine_password"
    private const val KEY = "private_network_sunshine_credentials_v1"

    data class Account(val username: String, val token: String, val server: String)
    data class Credentials(val username: String, val password: String)
    private data class Registry(val token: String, val hosts: Map<String, PrivateNetworkAccountClient.Host>)
    @Volatile private var registry: Registry? = null
    @Volatile private var inMemory: Credentials? = null

    private fun prefs(context: Context) = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

    fun account(context: Context): Account? {
        val preferences = prefs(context)
        val username = preferences.getString(ACCOUNT, null) ?: return null
        val token = preferences.getString(TOKEN, null) ?: return null
        val server = preferences.getString(SERVER, null) ?: return null
        return Account(username, token, server)
    }

    fun setHosts(context: Context, token: String, hosts: List<PrivateNetworkAccountClient.Host>) {
        if (account(context)?.token == token) registry = Registry(token, hosts.associateBy { canonicalId(it.id) })
    }

    fun host(context: Context, id: String?): PrivateNetworkAccountClient.Host? {
        val token = account(context)?.token ?: return null
        return registry?.takeIf { it.token == token }?.hosts?.get(id?.let(::canonicalId))
    }

    fun canonicalId(id: String) = id.lowercase().replace("-", "")

    fun remember(context: Context, username: String, password: String) {
        inMemory = Credentials(username, password)
        val cipherText = runCatching {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, key(create = true))
            cipher.updateAAD(username.toByteArray(Charsets.UTF_8))
            Base64.encodeToString(cipher.iv + cipher.doFinal(password.toByteArray(Charsets.UTF_8)), Base64.NO_WRAP)
        }.getOrNull()
        prefs(context).edit().putString(SECRET, cipherText).apply()
    }

    fun credentials(context: Context): Credentials? {
        val username = account(context)?.username ?: return null
        inMemory?.takeIf { it.username == username }?.let { return it }
        val encrypted = prefs(context).getString(SECRET, null) ?: return null
        return runCatching {
            val data = Base64.decode(encrypted, Base64.NO_WRAP)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, key(create = false), GCMParameterSpec(128, data, 0, 12))
            cipher.updateAAD(username.toByteArray(Charsets.UTF_8))
            Credentials(username, String(cipher.doFinal(data, 12, data.size - 12), Charsets.UTF_8))
        }.getOrNull()
    }

    fun forget(context: Context) {
        registry = null
        inMemory = null
        prefs(context).edit().remove(SECRET).apply()
    }

    private fun key(create: Boolean): SecretKey {
        val store = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (store.getKey(KEY, null) as? SecretKey)?.let { return it }
        check(create && Build.VERSION.SDK_INT >= Build.VERSION_CODES.M)
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        generator.init(KeyGenParameterSpec.Builder(KEY, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .build())
        return generator.generateKey()
    }
}
