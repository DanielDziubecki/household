# Restore PostgreSQL on Railway

Use [the daily backup setup and verification checklist](SIGN_IN_AND_RAILWAY.md#set-up-the-daily-private-backup) to verify the scheduled private copy with invented data.
A verified archive is not a restore rehearsal and does not clear the real-import gate.

Do not restore over the running PostgreSQL service, replace its volume or delete data to prove that a backup works.
The old volume-schedule and in-place restore checklist is withdrawn.
[#123](https://github.com/DanielDziubecki/household/issues/123) supplies the isolated rehearsal and replacement gate before the real data move.
