package com.amak.phonebridge

/**
 * What Decline and Hang up on the laptop end. Android lets an app end only the call you're in, even
 * while another one rings: a second caller has to be turned down some other way, or pressing Decline
 * would cut off the person you're talking to.
 */
object HangUp {
    enum class What { YOUR_CALL, THE_RINGING_ONE, NOTHING }

    /**
     * @param decline the button said Decline; null from an older Nyx on the laptop, which doesn't tell
     * @param rings a call is ringing at this moment
     * @param busy you're talking in another one
     */
    fun what(decline: Boolean?, rings: Boolean, busy: Boolean): What = when {
        !(decline ?: rings) -> What.YOUR_CALL
        !rings -> What.NOTHING // that caller gave up a moment before
        busy -> What.THE_RINGING_ONE
        else -> What.YOUR_CALL // the only one there is: Android turns it down
    }

    /** Whether a ringing call shown by this app is the phone's own kind, not one in WhatsApp or the like. */
    fun isPhoneApp(pkg: String, default: String?): Boolean =
        pkg == default || pkg.endsWith(".incallui") || pkg.endsWith(".dialer") || pkg == "com.android.phone" || pkg == "com.android.server.telecom"
}
