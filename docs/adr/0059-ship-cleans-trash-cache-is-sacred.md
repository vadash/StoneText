# Ship cleans staging trash and never touches the cache

Every ship run deletes `scratch/test-run`, `scratch/bin/*_wpftmp`, and `scratch/tmp` before staging, inside the existing clear-target guard. `cache/downloads` and `cache/vendor` are never deleted by ship. The 2.6M-entry scratch bulk is test and compiler litter, not product bytes.
