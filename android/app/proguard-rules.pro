# Nyx ships no third-party libraries. Components declared in the manifest (activity,
# services, receivers) are kept automatically; nothing is reached by reflection.
# One class is started by its name from outside: the call helper (CallHelper.kt).
-keep class com.amak.phonebridge.CallHelper { public static void main(java.lang.String[]); }
# Keep line numbers so crash reports from release builds stay readable.
-keepattributes SourceFile,LineNumberTable
-renamesourcefileattribute SourceFile
