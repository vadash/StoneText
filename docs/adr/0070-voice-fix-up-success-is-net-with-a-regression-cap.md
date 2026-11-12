# Voice fix-up success is net with a regression cap

The turn-level pass fixes ~27 and regresses ~22 per 100 BookNLP errors, so net alone passes both a harmful and a helpful change; success is fixed-minus-regressed per 100 errors with a regression cap of regressed at most one third of fixed.

## Considered Options

- Net only: rejected, it passes +27/−22 alongside +10/−5 without naming the user-visible damage.
- Zero-regression only: rejected, it blocks every recall gain on a pass whose drift is stable rather than stochastic.

## Consequences

- The real-book scorer reports fixed, regressed, and net per 100 errors, and a shape lands only when it clears the cap.
