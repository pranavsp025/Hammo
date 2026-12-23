# Hammo

A hamster who lives on your desktop, on GNOME (45 to 48) or Windows (10 and 11). He strolls along the bottom of the screen and on top of windows, and rides along when you move them.

## GNOME

```bash
./install.sh                                          # once, then log out and in
gnome-extensions enable hammo@pranavsp025.github.io   # wake him up
gnome-extensions disable hammo@pranavsp025.github.io  # send him away
```

## Windows

Open `site/Hammo.exe`. There is nothing to install. It isn't signed, so Windows may warn you the first time: press **More info**, then **Run anyway**. His icon next to the clock has **Start with Windows** and **Send him away**.

`windows/build.sh` makes the exe on Linux, with the .NET SDK or Docker. What is different there:

- He doesn't notice notifications or switching desktops.
- "Music" is any sound that lasts 5 seconds while nothing uses the microphone, so he keeps still in calls. He only checks how loud it is.

`windows/Hammo.cs` is the same hamster as `extension/extension.js`: when one changes, change the other.

## What he does

- **Click** him: he winks and you get a heart. If he was asleep, he wakes up.
- **Click him 4 times quickly**: he gets angry.
- **Right-click** him: he gets a cookie. Right-click again while he is busy: music, then the gym, then his ball.
- He also does all of these on his own, naps, gets confused now and then, and sleeps while you are away for 2 minutes or more.
- **Drag** him: he falls where you let go, onto a window or the bottom of the screen. From high up it hurts, and he cries.
- Close, minimise or cover the window he stands on: he is surprised.
- He climbs windows, and walks over to new ones.
- He dances while music or a video plays, lifts weights while the computer works hard, cries when the battery is low (plug in: cookie), and is lost without a network.
- Notifications startle him (not in Do Not Disturb), and so does a mouse that rushes at him. Leave it still near him, and he sleeps next to it.
- After an hour without a break he gets his ball out, and late at night he yawns. Switching workspaces quickly confuses him.
- He hides while something is fullscreen.

What he notices is in `extension/senses.js`. He only looks at whether something happened: he never reads notifications, song or window titles, and saves nothing.

`cut.py` makes `extension/frames/` from the sheets. Size, speed, and how often he does things are at the top of `extension/extension.js`; changes there need a new login.

`site/index.html` is his web page, with everything built in; keep `hammo.zip` next to it for the download button. After changing the extension, update the zip: `(cd extension && zip -r ../site/hammo.zip .)`
