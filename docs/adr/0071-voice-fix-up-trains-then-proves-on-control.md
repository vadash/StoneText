# Voice fix-up iterates on training chapters and proves on a control chapter

Prompt iteration tunes against committed training chapters only; the control chapter stays untouched until a shape lands, then proves it once against the fix-up net.

## Considered Options

- Iterating on every chapter including the control: rejected, it spends the only overfit guard and its proof value drops to zero.
- One chapter only: rejected, real-243 alone already plateaued at a net that fails the regression cap.
