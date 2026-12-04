#!/bin/bash
# Test dans l'émulateur : site de test (boutons, pub Skip, 2e fenêtre), série complète, captures d'écran
A=episode-video-android; R=$A/results; mkdir -p $R
shot() { timeout 30 adb exec-out screencap -p > $R/$1.png; }
adb install -r -g $A/build/esv.apk || exit 1
adb reverse tcp:8765 tcp:8765; adb reverse tcp:8766 tcp:8766
adb shell settings put global window_animation_scale 0
timeout 20 adb shell am start -n mg.iarrhi.esv/.MainActivity -d "http://127.0.0.1:8765/index.html" --ez auto true
sleep 25; shot 1-navigateur
timeout 20 adb shell am start -n mg.iarrhi.esv/.MainActivity --es panel workers; sleep 12; shot w1-travail; sleep 15; shot w2-travail; sleep 15; shot w3-travail
timeout 20 adb shell am start -n mg.iarrhi.esv/.MainActivity --es panel close; sleep 2
timeout 20 adb shell am start -n mg.iarrhi.esv/.MainActivity --es panel downloads; sleep 6; shot 2-file
for i in $(seq 1 40); do
  n=$(adb shell "ls /sdcard/Download/EpisodeSearchVideo/*/ 2>/dev/null" | grep -c "\.mp4\|\.ts")
  echo "attente $i : $n fichier(s)"; [ "$n" -ge 3 ] && break; sleep 10
done
shot 3-file-fin
timeout 20 adb shell am start -n mg.iarrhi.esv/.MainActivity --es panel drawer; sleep 4; shot 4-fenetres
timeout 20 adb shell am start -n mg.iarrhi.esv/.MainActivity -d "http://127.0.0.1:8765/hanime.html"; sleep 10
timeout 20 adb shell am start -n mg.iarrhi.esv/.MainActivity --es panel choose; sleep 5; shot 5-choisir-episodes
timeout 20 adb shell input keyevent KEYCODE_BACK; sleep 1
timeout 20 adb shell am start -n mg.iarrhi.esv/.MainActivity --es panel drawer; sleep 4; shot 6-fenetres-2
timeout 30 adb shell "ls -lR /sdcard/Download/EpisodeSearchVideo" > $R/fichiers.txt 2>&1
timeout 120 adb pull /sdcard/Download/EpisodeSearchVideo /tmp/dl >/dev/null 2>&1
find /tmp/dl -type f | while read -r f; do echo "$(basename "$f") $(stat -c %s "$f") o $(timeout 20 ffprobe -v error -show_entries format=duration -of csv=p=0 "$f") s" >> $R/fichiers.txt; done
timeout 30 adb shell cat /sdcard/Android/data/mg.iarrhi.esv/files/journal.txt > $R/journal.txt
timeout 30 adb logcat -d -s ESV:I AndroidRuntime:E > $R/logcat.txt
echo fini
