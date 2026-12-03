package com.amak.phonebridge

import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Pairing secrets, locked with a key that lives in Android's Keystore and can't be copied off
 * the phone. If this phone's Keystore doesn't work, a secret stays as it was: in Nyx's private
 * storage, which no other app can read.
 */
object SecretBox {
    private const val ALIAS = "nyx_pairings"
    private const val MARK = "ks1:"

    fun isSealed(s: String) = s.startsWith(MARK)

    @Synchronized
    private fun key(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        val g = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        g.init(KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setKeySize(256).build())
        return g.generateKey()
    }

    /** The locked form, once it has been opened again and is the same; else the secret as it is. */
    fun seal(secret: String): String {
        if (secret.isEmpty() || isSealed(secret)) return secret
        return try {
            val c = Cipher.getInstance("AES/GCM/NoPadding")
            c.init(Cipher.ENCRYPT_MODE, key())
            val out = MARK + LinkCipher.b64(c.iv + c.doFinal(secret.toByteArray(Charsets.UTF_8)))
            if (open(out) == secret) out else secret
        } catch (e: Exception) { secret }
    }

    /** Null when it can't be opened (the phone has to pair again). */
    fun open(s: String): String? {
        if (!isSealed(s)) return s
        return try {
            val b = LinkCipher.unb64(s.substring(MARK.length))
            val c = Cipher.getInstance("AES/GCM/NoPadding")
            c.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, b, 0, 12))
            String(c.doFinal(b, 12, b.size - 12), Charsets.UTF_8)
        } catch (e: Exception) { null }
    }
}
