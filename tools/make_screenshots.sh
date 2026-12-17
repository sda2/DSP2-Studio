#!/bin/sh
# Renders the documentation screenshots with the --shots test aid of DSP2-Studio (no device access).
# Needs two coding backups: BMW firmware (BMW=...) and mod firmware with delay values (MOD=...).
#   BMW=backup_bmw.json MOD=backup_mod.json sh tools/make_screenshots.sh
set -e
cd "$(dirname "$0")/.."
EXE=artifacts/publish/DSP2-Studio.exe
T=$(mktemp -d)
"$EXE" "$BMW" --shots "$T/bmw"
"$EXE" "$MOD" --shots "$T/mod"
I=docs/img; mkdir -p $I
cp "$T/mod/01_Overview.png"            $I/overview.png
cp "$T/mod/02_Delay.png"               $I/delay.png
cp "$T/mod/04_Signal_flow.png"         $I/signal-flow.png
cp "$T/mod/14_Firmware.png"            $I/firmware.png
cp "$T/bmw/01_Overview.png"            $I/overview-bmw.png
cp "$T/bmw/20_Overview_sum_left.png"   $I/overview-sum.png
cp "$T/bmw/17_Crossover_dialog.png"    $I/crossover.png
cp "$T/bmw/18_Copy_dialog.png"         $I/copy-output.png
cp "$T/bmw/26_Editor.png"              $I/filter-editor.png
cp "$T/bmw/02_Loudness.png"            $I/loudness.png
cp "$T/bmw/04_Response.png"            $I/response.png
cp "$T/bmw/08_Timing.png"              $I/timing.png
cp "$T/bmw/09_Coding.png"              $I/coding.png
cp "$T/bmw/12_Dynamics.png"            $I/dynamics.png
cp "$T/bmw/27_Dialog_build_mod.png"    $I/dialog-build-mod.png
cp "$T/bmw/28_Dialog_flash_incar.png"  $I/dialog-flash-incar.png
rm -rf "$T"
echo "screenshots in $I"
