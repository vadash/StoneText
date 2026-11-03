# The casting picker is three provider columns under one scroll

Six independently scrolling columns left roughly 143px per column at the 1100px minimum, so voice
names wrapped and six scrollbars could drift out of alignment with each other. The picker is now one
shared vertical scroll over three provider columns, each stacked female then male with a hairline
between the sections, so a row fits on one line and the whole cast is comparable in one gesture. Six
columns sharing one scrollbar was rejected because the width stays 143px, and a flat voice list with a
provider filter loses the side-by-side comparison that is the screen's whole job.
