#!/bin/bash
# Construction sans Gradle : aapt2 + javac + d8 + apksigner (outils du SDK Android)
set -e
cd "$(dirname "$0")"
BT=${BUILD_TOOLS:-$(ls -d $ANDROID_HOME/build-tools/* | sort -V | tail -1)}
PLAT=${PLATFORM:-$(ls -d $ANDROID_HOME/platforms/android-* | sort -V | tail -1)}
AJ=$PLAT/android.jar
rm -rf build && mkdir -p build/classes build/res
$BT/aapt2 compile --dir res -o build/res/res.zip
$BT/aapt2 link -I $AJ --manifest AndroidManifest.xml -A assets -o build/base.apk build/res/res.zip --min-sdk-version 21 --target-sdk-version 29 --version-code ${VCODE:-1} --version-name ${VNAME:-1.0}
javac --release 8 -encoding UTF-8 -nowarn -cp $AJ -d build/classes src/mg/iarrhi/esv/*.java
$BT/d8 --release --min-api 21 --lib $AJ --output build $(find build/classes -name '*.class')
cd build && cp base.apk unsigned.apk && zip -q -j unsigned.apk classes.dex && cd ..
$BT/zipalign -f -p 4 build/unsigned.apk build/aligned.apk
echo "APK non signé : build/aligned.apk"
if [ -n "$KS" ]; then
  $BT/apksigner sign --ks "$KS" --ks-pass pass:"$KSPASS" --ks-key-alias "${KSALIAS:-esv}" --out build/esv.apk build/aligned.apk
  echo "APK signé : build/esv.apk"
fi
