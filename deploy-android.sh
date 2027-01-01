#!/bin/bash
# Build the Android APK, copy it to the connected phone, install it, and open it.
# Run from anywhere:
#   /Users/sebastianmartin/ProyectoX/Unity/Tuli/deploy-android.sh

set -euo pipefail

PROJECT="$(cd "$(dirname "$0")" && pwd)"
EDITOR_VERSION="6000.7.0f1"
UNITY_EDITOR="/Applications/Unity/Hub/Editor/${EDITOR_VERSION}/Unity.app/Contents/MacOS/Unity"
UNITY_SDK="/Applications/Unity/Hub/Editor/${EDITOR_VERSION}/PlaybackEngines/AndroidPlayer/SDK"
APK="${PROJECT}/Builds/Android/BossRoom.apk"
REMOTE_APK="/data/local/tmp/BossRoom.apk"
PACKAGE="com.tuli.bossroom"
ACTIVITY="com.unity3d.player.UnityPlayerActivity"
LOG="${PROJECT}/Logs/deploy-android.log"

fail() {
    echo "error: $*" >&2
    exit 1
}

find_adb() {
    if command -v adb >/dev/null 2>&1; then
        command -v adb
        return
    fi
    if [ -x "${UNITY_SDK}/platform-tools/adb" ]; then
        echo "${UNITY_SDK}/platform-tools/adb"
        return
    fi
    if [ -x "${HOME}/Library/Android/sdk/platform-tools/adb" ]; then
        echo "${HOME}/Library/Android/sdk/platform-tools/adb"
        return
    fi
    fail "adb was not found. Install Android platform-tools, or use the adb that ships with Unity ${EDITOR_VERSION}."
}

ADB="$(find_adb)"

if [ ! -x "$UNITY_EDITOR" ]; then
    fail "Unity ${EDITOR_VERSION} was not found at ${UNITY_EDITOR}."
fi

DEVICE_LINES="$("$ADB" devices | awk 'NR > 1 && $2 == "device" { print $1 }')"
DEVICE_COUNT="$(printf '%s\n' "$DEVICE_LINES" | awk 'NF { count++ } END { print count + 0 }')"

if [ -n "${ANDROID_SERIAL:-}" ]; then
    SERIAL="$ANDROID_SERIAL"
    printf '%s\n' "$DEVICE_LINES" | grep -qx "$SERIAL" || fail "Phone ${SERIAL} is not connected and authorized."
elif [ "$DEVICE_COUNT" -eq 1 ]; then
    SERIAL="$(printf '%s\n' "$DEVICE_LINES" | awk 'NF { print; exit }')"
elif [ "$DEVICE_COUNT" -eq 0 ]; then
    fail "No authorized Android phone is connected. Plug in the phone, unlock it, and accept USB debugging."
else
    fail "More than one Android phone is connected. Set ANDROID_SERIAL to the phone to use."
fi

mkdir -p "${PROJECT}/Builds/Android" "${PROJECT}/Logs"

echo "Building ${APK}"
if command -v unity >/dev/null 2>&1; then
    unity build "$PROJECT" \
        --target Android \
        --execute-method AndroidDebugBuild.PerformBuild \
        --output "$APK" \
        --editor-version "$EDITOR_VERSION" \
        --android-export-type apk \
        --allow-dirty-build \
        --log-file "$LOG" \
        --no-provenance
else
    if pgrep -f "Unity.app/Contents/MacOS/Unity -projectpath ${PROJECT}" >/dev/null 2>&1; then
        fail "The Unity editor already has this project open, and the unity CLI is not on PATH. Close the editor, or install the Unity CLI, then run this script again."
    fi
    "$UNITY_EDITOR" \
        -batchmode \
        -nographics \
        -quit \
        -projectPath "$PROJECT" \
        -buildTarget Android \
        -executeMethod AndroidDebugBuild.PerformBuild \
        -buildOutput "$APK" \
        -logFile "$LOG"
fi

[ -f "$APK" ] || fail "The Android build finished without writing ${APK}. See ${LOG}."

echo "Copying ${APK} to ${SERIAL}"
"$ADB" -s "$SERIAL" push "$APK" "$REMOTE_APK"

echo "Installing ${PACKAGE}"
INSTALL_OUT="$("$ADB" -s "$SERIAL" shell pm install -r "$REMOTE_APK")"
printf '%s\n' "$INSTALL_OUT"
printf '%s\n' "$INSTALL_OUT" | grep -q "Success" || fail "Install failed on ${SERIAL}."

echo "Opening ${PACKAGE}/${ACTIVITY}"
"$ADB" -s "$SERIAL" shell am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -n "${PACKAGE}/${ACTIVITY}"

echo "Done. ${PACKAGE} is installed and open on ${SERIAL}."
