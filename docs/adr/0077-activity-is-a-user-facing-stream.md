# Activity is a user-facing stream; the log file is diagnostics

`Activity` needs a stream of facts, but the daily Serilog file is a forensic record with ids, stack
traces, and a fixed template, and the app never reads it back. A new in-memory `ActivityLog`
receives user-facing facts from the workflow and view models, keeps 500 entries for the session, and
groups them by run; the dock renders that stream and never parses the file. Session-only retention
keeps the file as the durable record and avoids replaying old diagnostics into the UI, and parsing
the file or adding a second Serilog sink was rejected because it would expose raw ids or couple the
UI to the logging library; ADR-0030 and ADR-0031 stand.
