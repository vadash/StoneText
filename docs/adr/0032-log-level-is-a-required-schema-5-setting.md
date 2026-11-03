# Log level is a required schema-5 setting

`log.level` joins `config.json` as a required value — `error`, `warning`, `info`, or `debug`, shipped as `error` — and `schema_version` moves from 4 to 5, so an existing configuration is refused by name until it gains the key. The alternative, an optional key falling back to a hidden default, is what the configuration store is built to refuse: a level that is absent in the file lets the same configuration mean different things on different machines, and no test can then name the value a launch actually ran at.
