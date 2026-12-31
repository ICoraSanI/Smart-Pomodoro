# Audio assets

The package includes 17 original procedural mono PCM WAV files, distributed under the project MIT license. Bell, Success, Rain, Ocean, White noise and Brown noise were supplied in the earlier candidate. The remaining eight effects and three ambient tracks were synthesized using the included Python 3 script in audio/generate.py. The forest, fireplace and coffee shop sounds use synthetic noise and tones. They contain no field recordings or samples of existing music.

NAudio.Core and NAudio.WinMM 2.2.1 use the [NAudio MIT license](../licenses/NAudio-LICENSE.txt). Windows ACM handles MP3 decoding. The test MP3 was generated locally from Bell.wav and is excluded from distribution. Imported files are copied into the profile audio folder. Removing a selection leaves its file available for recovery. Missing paths fall back to the selected built-in sound.
