# The supported display is 1920x1080, windowed-maximized

The review proposed a 1024x640 floor with a two-column picker for 125% scaling on a 1366x768 panel,
but the Casting picker's three-column comparison is the screen's job and a second responsive layout
would have to be maintained. StoneText now targets a 1920x1080 display, opens windowed-maximized with
the Windows taskbar visible, and keeps 1140x700 as the restored floor; smaller displays and a 1024
layout are out of scope. ADR-0034's three-column picker stands.
