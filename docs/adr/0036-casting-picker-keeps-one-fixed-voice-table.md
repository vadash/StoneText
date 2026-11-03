# The casting picker keeps one fixed voice table for every role

Every role switch rebuilt the picker's rows and then brought the new role's current voice into view,
so the shared scroll jumped all three columns and the user lost their place; a role-wide refusal
(fallback rows) also repeated one sentence on every row. The picker now shows one voice offer for
every role — the catalog narrowed only by the accent selection and the name filter — and a role
change restates each row's mark without moving, hiding, or re-scrolling a row, while the picker title
names the role's current voice. Scrolling only when the current voice lies outside the viewport was
rejected because it is still a jump, and the off-screen row's highlight is what made the move
necessary in the first place; scoping the offer per role was rejected because positions move with it.
Consequence: a refusal is stated once, on the click that asks for it, and a row never carries a
role-wide sentence.
