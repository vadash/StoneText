# A provider is named in a header band, not painted under its rows

The two provider grounds (`#17303f` and `#173324` on `#262626`) covered most of the casting screen at
1.1:1 and left no room above the page, so the selection ground had to be deepened to `#1a4468` — only
1.35:1 from the Edge ground — before a selected row could be seen at all; three near-black blues then
competed on one screen and none of them read as a state. Provider identity is now a tinted header band
plus a 2px rule at the top of its group, and the rows sit on the page ground. Keeping the full ground
and darkening the selection further was rejected: that was the 4.2.1 fix, and it deepens the same
competition. Dropping provider colour entirely was rejected as well, because the groups would then
differ only by a 12px name.
