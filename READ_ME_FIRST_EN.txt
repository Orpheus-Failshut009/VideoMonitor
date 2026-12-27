Video Monitor (Mad Island MOD) v0.20.0 - Installation
Author: Orpheus_f009 / License: MIT (LICENSE.txt)

■ Requirements
- Mad Island (Steam)
- BepInEx 5.4.x (Mono) already installed
- (optional) ffmpeg ... only if you want to play webm (VP9) / mkv or flac / opus etc. See the README for details

■ Installation
Copy the two folders "BepInEx" and "Mad Island_Data" in this zip
into the Mad Island game folder (where Mad Island.exe is).
(In Steam, right-click the game -> "Manage" -> "Browse local files".)

After copying:
  Mad Island\BepInEx\plugins\VideoMonitor\ ... the MOD itself
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitor\      ... monitor furniture (with stand)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorWall\  ... monitor furniture (no stand)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorDJBooth\    ... music device (DJ Booth)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorMiniCompo\  ... music device (Mini Stereo)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorWalkman\    ... Walkman (inventory item)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorFrame\       ... Picture Frame (landscape)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorFrameV\      ... Picture Frame (portrait)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorPhotoFrame\  ... Photo Frame (landscape)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorPhotoFrameV\ ... Photo Frame (portrait)

Put images for the picture/photo frames in this folder (created on first launch):
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Images\

■ Usage, settings and license notices
See BepInEx\plugins\VideoMonitor\README_EN.txt

■ Uninstall
Delete the 10 folders above (it is safer to put away the Walkman in your inventory and placed furniture first).
Also deleting the following removes all data the MOD created:
  Mad Island\BepInEx\config\madisland.videomonitor.cfg   ... settings
  Mad Island\BepInEx\config\VideoMonitor_urls.txt         ... URLs and playlist names remembered per device
  Mad Island\BepInEx\config\VideoMonitor_playlists\        ... song playlists
  Mad Island\BepInEx\config\VideoMonitor_video_playlists\  ... video playlists
  Mad Island\BepInEx\config\VideoMonitor_frames.txt       ... per-frame image and display settings
  Mad Island\BepInEx\config\VideoMonitor_crops.txt        ... frame trim areas
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Images\  ... image folder (note: the images in it are deleted too)
  %APPDATA%\videomonitor-browser                          ... cookies and cache of the built-in browser
