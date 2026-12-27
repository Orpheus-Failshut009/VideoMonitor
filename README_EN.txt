Video Monitor (Mad Island MOD) v0.20.0
==========================================

Adds monitor furniture to the game so you can play videos in it.
It plays video files on your PC, direct links to video files, YouTube and Niconico.
Music devices (DJ Booth, Mini Stereo) and the portable Walkman play the same things as audio only.
Monitors, music devices and the Walkman can all play playlists in order.
Picture frames and photo frames show images (including animated GIFs) or slideshows.

* This is an unofficial MOD. It is not affiliated with the developers of Mad Island, YouTube (Google) or Niconico (DWANGO).


■ Requirements
- Mad Island (Steam)
- BepInEx 5.4.x (Mono) ... install it separately (not included in this MOD)
- ffmpeg (optional) ... only if you want to play webm (VP9) / mkv / avi videos, or flac / opus / wma songs. See "Installing ffmpeg" below
- Internet connection (to play YouTube, Niconico and direct links)

Tested with: Mad Island (after the November 2026 update that added the Fabrication Terminal) / BepInEx 5.4.21


■ Installation
Copy the two included folders "BepInEx" and "Mad Island_Data"
into the Mad Island game folder (where Mad Island.exe is).
(In Steam, right-click the game -> "Manage" -> "Browse local files".)

  Mad Island\BepInEx\plugins\VideoMonitor\                                  ... the MOD itself
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitor\      ... monitor furniture (with stand)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorWall\  ... monitor furniture (no stand)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorDJBooth\    ... music device (DJ Booth)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorMiniCompo\  ... music device (Mini Stereo)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorWalkman\    ... Walkman (inventory item)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorFrame\       ... Picture Frame (landscape) (wall)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorFrameV\      ... Picture Frame (portrait) (wall)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorPhotoFrame\  ... Photo Frame (landscape) (desk)
  Mad Island\Mad Island_Data\StreamingAssets\MOD\Contents\VideoMonitorPhotoFrameV\ ... Photo Frame (portrait) (desk)
  * The furniture is loaded as the game's official Workshop local items

The MOD follows the game's language setting (Japanese / English). Chinese uses English text.


■ Crafting the furniture
The furniture is made at workbenches with materials.

  Video Monitor (with / no stand) ... Iron Ingot 2, Glass 2, Eleceel Muscle 1 (Cassie's crafting)
  DJ Booth, Mini Stereo           ... Iron Ingot 2, Melody floor 1, Eleceel Muscle 1 (Cassie's crafting)
  Walkman                         ... Iron Ingot 1, Melody floor 1, Core 1 (Cassie's crafting)
  Picture Frame (landscape / portrait) ... Branch 4, Fabric 2 (Wood Workbench)
  Photo Frame (landscape / portrait)   ... Branch 2, Fabric 1 (Wood Workbench)

- Cassie's crafting can be used from Cassie herself, the Cassie Workbench, or the Fabrication Terminal
  (when a Cassie Workbench is installed in it).
- [Craft] Mode in the settings file changes how they are made.
    Recipe   ... at workbenches with materials (default)
    Workshop ... in the Workshop tab of crafting without materials, as before
    Both     ... both
  CassieCraftID / WoodBenchID change which craft screens get the recipes.


■ How to use
1. Make "Video Monitor" or "Video Monitor (no stand)" with Cassie's crafting and place it (see "Crafting the furniture")
2. Examine the placed monitor to open this menu
   - Choose file ... lists the video folder; click to play
                     Hovering over a video shows its thumbnail on the right (the same one Explorer shows)
   - Enter URL     ... a full path to a file on your PC, a direct link to a video file, or a YouTube / Niconico video page URL
   - Playlist      ... create, edit and play video playlists (see "Playlists" below)
   - Play/Pause, Stop, Next video (while playing a playlist), Volume
   - "Play/Pause in N sec" ... plays or pauses after a short wait (default 10 sec, [Playback] DelaySeconds).
                     Handy for making edit points when recording. Press again while waiting to cancel
                     (also in the music device menu)
   - Auto glow: ON/OFF ... when ON the screen glows and looks equally bright day or night.
                     When OFF it gets darker with the surrounding light (day/night)
   - Screen brightness ... cycles 50% / 75% / 100% / 125% / 150%
                     (auto glow and brightness are remembered per monitor. The default auto glow for newly placed
                     monitors is [Screen] AutoGlowDefault)
   - Skip ad (YouTube) / Comments: ON/OFF (Niconico)
   - Resize / Adjust position (the game's own feature, same as other Workshop furniture)


■ Folders shown in the file picker
- BepInEx\plugins\VideoMonitor\videos (the easiest place; created on first launch)
- The Windows "Videos" folder
- Folders listed in the ExtraFolders setting (separate several with ;)
Subfolders can be opened too. "Open folder" opens Explorer.


■ Supported formats
- mp4 (H.264) plays as is
- webm plays as is if possible; if not (VP9 etc.) it is converted to mp4 automatically
- mkv / avi / flv / ts etc. are converted automatically from the start
Conversion needs ffmpeg (below). Each video is converted only the first time;
the result is saved in VideoMonitor\cache and plays immediately from the second time on.


■ Installing ffmpeg (optional)
ffmpeg is not included. If you need it, install it in one of these ways.

(A) Install with winget (recommended)
    Run this in Command Prompt or PowerShell:
        winget install Gyan.FFmpeg
    The MOD finds the install location automatically.

(B) Place it manually
    Get a Windows build of ffmpeg (from the official site https://ffmpeg.org/download.html
    you can go to the Windows build download pages), and put ffmpeg.exe from it in
        BepInEx\plugins\VideoMonitor\
    To use a different location, write its path in [Convert] FfmpegPath.

ffmpeg is software from the FFmpeg project and is distributed under the LGPL / GPL.
Please follow the license of the build you obtained.


■ YouTube / Niconico
Paste a video page URL into "Enter URL" to play it.
  e.g. https://www.youtube.com/watch?v=xxxxxxxxxxx / https://youtu.be/xxxxxxxxxxx
       https://www.nicovideo.jp/watch/sm9 / https://nico.ms/sm9

An invisible browser (Electron) runs behind the game, and the official player's picture is shown on the monitor.
- Niconico plays in the official embedded player, with comments (can be toggled in the menu)
- YouTube ads play as well. Skippable ads can be skipped with "Skip ad"
- Sound comes directly from the browser (the game adjusts its volume by distance from the monitor)
- Videos that do not allow embedding, sensitive videos, paid videos, etc. may not play

The first time only, the browser (Electron, about 120 MB) is downloaded automatically from Electron's official GitHub,
checked against the official hash (SHA-256) to make sure it is genuine,
and extracted to BepInEx\plugins\VideoMonitor\browser.
- The browser closes together with the game
- This browser can only open YouTube and Niconico pages (navigation to other sites is blocked)
- It never grants file downloads or camera, microphone or location permissions
- Quality and load can be changed with [Browser] Width / Height / Fps

□ Updating the browser (Electron)
  Electron is based on Chromium (the core of Chrome); an old version does not get security fixes.
  To update to a newer version:
  1. Quit the game
  2. Open BepInEx\config\madisland.videomonitor.cfg and change ElectronVersion under [Browser]
     to the version you want (e.g. ElectronVersion = 44.5.1 -> a newer number)
     Version numbers are listed at https://releases.electronjs.org/ (without the leading v)
  3. Start the game and play YouTube or Niconico; that version is downloaded automatically
     It is checked against the hashes published by Electron (SHASUMS256.txt),
     and not used if they do not match
  * Only 44.5.1 has been tested. If it does not work well, go back to 44.5.1
  * A very different version (different major version) may not work
  * Old versions remain in BepInEx\plugins\VideoMonitor\browser\electron-<version>;
    you can delete those folders when no longer needed


■ Music devices (DJ Booth, Mini Stereo)
Make a "DJ Booth" or "Mini Stereo" with Cassie's crafting, place it and examine it to open the menu.
It plays audio only, no picture (the two differ only in looks; they work the same).
  - Choose song ... lists the music folder; click to play one song
  - Enter URL   ... plays one song from a full path on your PC, a direct link, or a YouTube / Niconico URL
  - Playlist    ... create, edit and play playlists (below)
  - Play/Pause, Stop, Next song (while playing a playlist), Volume, Skip ad (YouTube)

Folders shown in "Choose song":
- BepInEx\plugins\VideoMonitor\music (created on first launch)
- The Windows "Music" folder
- Folders listed in [Music] ExtraFolders (separate several with ;)

Supported formats:
- mp3 / ogg / wav ... play as is
- mp4 / m4a / webm etc. ... audio only (converted with ffmpeg if it cannot be played)
- flac / opus / wma / mkv etc. ... converted to ogg with ffmpeg before playing (first time only; saved in cache)
- YouTube / Niconico ... the official player plays in the hidden browser and only the audio is heard (no picture is sent to the game)
  * The MOD does not extract and download audio (to respect each service's terms).
    Because of that, YouTube ad audio plays as well.

■ Walkman
Making a "Walkman" with Cassie's crafting puts it in your inventory (it is not placed).
Use it from the inventory to open the menu (Choose song, Enter URL, Playlist, Play/Pause, Stop, Next song, Volume, Skip ad).
- Playback works the same as the music devices (local, YouTube, Niconico, playlists)
- The sound does not get quieter with distance; it is the same volume wherever you are
- It pauses when the Walkman leaves your inventory (put in storage or dropped) or when you die.
  Use the Walkman again and press "Play" to continue
- Reloading the game stops it (it can resume automatically after loading; see "Auto-play after loading" below)
- Switching the controlled character does not stop it or start it on its own


■ Playlists
Mix local files and YouTube / Niconico URLs and play them in order.
Monitor playlists (videos) and music device / Walkman playlists (songs) are separate.
- Save them with a name; any device of the same kind can choose them
- Add songs (from files / URLs), reorder (↑↓), remove (×)
- Shuffle (ON/OFF), Repeat (off / all / one)
- Click a song name to play from that song
- While a playlist is playing, choosing a song with "Choose song" or "Enter URL" keeps the playlist going.
  If the song is in the playlist it jumps there (then continues with the next song); if not, that one song is played
  and then the playlist continues. To go back to single-song playback, press "Stop playlist"
  in the playlist screen (in the menu for the Walkman)
- Songs that cannot be played (deleted, private, sensitive, missing file, etc.) are tried once and skipped.
  If 3 songs in a row cannot be played, the whole playlist stops
- YouTube / Niconico songs show their titles in the list once they have been played
- A playlist remembers the last song played. When you continue after reloading (auto-play or manual)
  or after restarting the game, it starts from the beginning of that song.
  Choosing the playlist again starts from the first song (random with shuffle)
- Only playlists you started yourself advance to the next song (they never start on their own at launch or load)
- A device playing a playlist does not share playback with other devices, even for the same video/song (each advances separately).
  So if you play the same playlist on several devices at once, the same online video/song can only play
  on up to [Limits] MaxOnlinePlayers devices (playlists on extra devices stop)
Each playlist is saved as a text file (one song per line; you can edit it in Notepad).
  Songs (music devices, Walkman) ... BepInEx\config\VideoMonitor_playlists\
  Videos (monitors)              ... BepInEx\config\VideoMonitor_video_playlists\


■ Design choices to avoid burdening sites
- The same video shares one playback (fixed)
  Showing the same URL or file on several monitors uses one playback (traffic and view count).
  Pause and stop apply to all monitors showing it.
- Limits on simultaneous playback (monitors and music devices are counted together)
  Online videos/songs ... how many devices can play the same video/song at once: [Limits] MaxOnlinePlayers (default 2, max 5)
                          * different videos are counted separately
  Local videos/songs  ... [Limits] LocalUnlimited (default: unlimited). Without unlimited, MaxLocalPlayers (default 5, max 10)
  * Music devices, the Walkman and monitors playing playlists do not share playback, even for the same video/song
  The maximums cannot be exceeded even by editing the settings file directly.
- YouTube / Niconico do not loop (default)
  They stop at the end and do not go on to YouTube's "next video".
  Turning on [Browser] WebLoop repeats them WebLoopCount times (1-50).
- Direct-link videos are downloaded only once
  After that the local file (VideoMonitor\cache) is played. Only one download runs at a time overall (fixed).
  If the site refuses (401/403/404 etc.) or it is not a video file, it stops there
  and does not try again (at most one access per input).
  A site that answers "busy" (429/503) is not accessed for 10 minutes.
- Automatic pause when you walk away
  Playback pauses when you move a certain distance away from the monitor (default 35) and resumes when you come back.
  It also pauses when the monitor becomes inactive, e.g. when changing areas ([Playback] AutoPause / AutoPauseDistance).
- Nothing happens automatically
  If loading fails, it is not retried automatically (fixed).
  Nothing plays automatically when starting or loading the game (default; see "Auto-play after loading" below).


■ Auto-play after loading (all off by default)
You can choose per device type whether to continue automatically (the last video/song or playlist)
when the game is loaded ([AutoPlay]).
  MonitorOnLoad ... monitors
  MusicOnLoad   ... DJ Booth, Mini Stereo
  WalkmanOnLoad ... Walkman (only when it is in your inventory)
Enabled devices near you start playing as soon as you enter the island. Devices far away
load only when the player comes near (to reduce site access and PC load).
Devices you have already operated yourself (play, stop, etc.) before then do not start automatically.
Devices stopped with "Stop" before saving do not start automatically on the next load (devices stopped with "Pause" do).


■ Picture frames and photo frames
Make "Picture Frame (landscape)", "Picture Frame (portrait)", "Photo Frame (landscape)" or "Photo Frame (portrait)"
at the Wood Workbench, place it and examine it to open the menu.
  - Choose image ... lists images. Click an image to show it
                 Tabs: Images (image folder) / Pictures (Windows "Pictures") / Folders on this PC (choose any folder from a drive)
                 Hovering over an image shows its thumbnail on the right
                 "Slideshow of this folder" shows the images in the folder in turn
  - Next image, Previous image, Pause/Resume slideshow (during a slideshow)
  - Interval ... 5 sec -> 10 sec -> 30 sec -> 1 min -> 3 min -> 10 min (during a slideshow)
  - Order ... by name / random (during a slideshow)
  - Display ... switches each time you press it
      Fit             ... scaled down so the whole image is visible (there may be margins in the frame)
      Fit (no margin) ... same size as Fit, but the frame shrinks by the margins to fit the picture exactly
                          (only this MOD's frames; the corners, wood thickness and desk legs do not change)
      Fill            ... fills the frame, cutting off what sticks out
      Stretch         ... stretches the whole image to fill the frame (aspect ratio changes)
  - White mat ... on / off ("off" hides the mat and extends the image to the inside of the wooden frame; works in every display mode)
  - Transparent areas ... color used for transparent parts of the image. Each press: White -> Black -> Gray
  - Brightness ... photo brightness. Each press: 80 -> 70 -> 60 -> 50 -> 100 -> 90 -> 80% (default 80%)
               Starts a little dark because the game's lighting tends to blow out white areas
  - Day/night light ... follow (default) / fixed
               follow: the photo gets darker and takes on the tint of the game's light at dark times (night etc.), changing smoothly over about 10 seconds
                       At bright times the "Brightness" setting is used as is. Lamps and other lights are not considered, so use "fixed" in a bright room
  - Trim ... opens a screen to choose which part of the image is shown in the frame
                 Drag inside the box: move / drag edges or corners: resize / drag outside: draw a new box
                 With "Match the frame shape" on, the box keeps the frame's aspect ratio
                 "Largest in frame shape", "Reset to whole image", "OK", "Cancel (Esc)"
                 The frame updates live while you drag. The area is saved per frame and per image
                 (in a slideshow the same area is used each time that image is shown; images do not change while trimming)
  - Remove image
  - Resize / Adjust position
Image folder: Mad Island\Mad Island_Data\StreamingAssets\MOD\Images
  (created on first launch. Make subfolders to organize images and run a slideshow per folder)
Supported formats: jpg / jpeg / png / gif (animated GIFs animate)
- Adding or removing images in the folder during a slideshow takes effect from the next change
- Frames far away (default 40 or more) stop GIF animation and slideshows to reduce PC load
- Large images are scaled down to 2048 px when loaded ([Frame] MaxTextureSize)
- Each frame's image, display mode and interval are saved per location (kept when moved with Adjust position)
- [Frame] settings: ImagesFolder (change the image folder), ExtraFolders (add folders),
  ShowWindowsPictures (show the Windows "Pictures" tab, default true), DefaultInterval (default interval), ActiveDistance


■ Remote control while flying the drone
While flying the drone, press N to open the remote (the key is shown at the bottom left).
  - Monitors, DJ Booths, Mini Stereos and the Walkman are listed nearest to the drone first
  - Choose one to choose files (songs), open playlists, Play/Pause, Stop, Previous/Next, Volume, Skip ad
  - While the remote or a picker is open the drone stops (it can move again when closed)
  - While flying the drone you hear from the drone's position (monitors near the drone are louder)
  - URLs cannot be entered while flying the drone (the game's input field is hidden)
[Drone] settings: RemoteKey (key), ShowHint (bottom-left hint), ListenFromDrone (hear from the drone's position)


■ Game BGM
While a video or song is playing and you are within hearing range, the game's BGM fades out over about 1 second.
It comes back when you move away, pause or stop. Ambient sounds, effects and voices are unaffected.
If you don't want this, set [Playback] MuteGameBgm to false.


■ Settings
BepInEx\config\madisland.videomonitor.cfg (created after the first launch)


■ Data this MOD stores on your PC
- BepInEx\config\madisland.videomonitor.cfg ... settings
- BepInEx\config\VideoMonitor_urls.txt ... per monitor / music device / Walkman: the last URL / file path / playlist name played,
  the last song played in the playlist, and each monitor's auto glow and screen brightness
- BepInEx\config\VideoMonitor_playlists\ ... song playlists
- BepInEx\config\VideoMonitor_video_playlists\ ... video playlists
- BepInEx\config\VideoMonitor_frames.txt ... per picture/photo frame: image, display mode and slideshow settings
- BepInEx\config\VideoMonitor_crops.txt ... trim areas per picture/photo frame and per image
- Mad Island_Data\StreamingAssets\MOD\Images\ ... image folder (images you put there stay as they are)
- BepInEx\plugins\VideoMonitor\browser ... the browser (Electron)
- BepInEx\plugins\VideoMonitor\cache ... converted videos/songs and downloaded direct links (safe to delete)
- %APPDATA%\videomonitor-browser ... cookies and cache of the built-in browser
The MOD never sends this data to the author or third parties
(communication with YouTube / Niconico is the same as viewing them in a normal browser).


■ Uninstall
Delete the 10 installed folders (BepInEx\plugins\VideoMonitor and the 9 folders starting with VideoMonitor in MOD\Contents).
* It is safer to put away the Walkman in your inventory and placed furniture first.
Also deleting the "Data this MOD stores" above removes everything the MOD created.


■ Notes
- Always back up your save data before use.
- Only play videos you have the right to watch and use.
- Use YouTube and Niconico in accordance with each service's terms of use.
- The author is not responsible for any damage caused by using this MOD.
- The MOD may stop working after game updates.


■ License
This MOD (program and furniture images) is released under the MIT License.
See LICENSE.txt at the top of the distribution zip for the full text.

  Copyright (c) 2026 Orpheus_f009

* The included furniture images (monitor.png etc.) contain embedded provenance information
  (C2PA / Content Credentials) describing how the images were made.


■ Software used / references
- Electron (MIT License, Copyright (c) Electron contributors / GitHub Inc.)
  https://www.electronjs.org/
  Used to play YouTube / Niconico. Not included in this MOD; downloaded from the official GitHub the first time.
  The license texts are in LICENSE and LICENSES.chromium.html in the extracted browser folder.
- ffmpeg (LGPL / GPL) https://ffmpeg.org/
  Used for video conversion (optional, not included).
- BepInEx (LGPL-2.1) https://github.com/BepInEx/BepInEx
  HarmonyX (MIT License) https://github.com/BepInEx/HarmonyX
  Used to load the MOD and patch the game (not included).
- References for controlling the Niconico embedded player (postMessage)
  - Unofficial reference for the Niconico embedded player API (by xpadev)
    https://zenn.dev/xpadev/articles/8f742c8f8ce3d0
  - niconico-embed-player (by piro0919, MIT License)
    https://github.com/piro0919/niconico-embed-player
  * No code from either is used; only information about how to control the player was referenced.
