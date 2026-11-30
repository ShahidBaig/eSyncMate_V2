#!/bin/bash
# Runs a query (arg 1) or a file (-f path) against the DEV DB named in eSyncMate.Processor/appsettings.json.
# Refuses anything that is not eSyncmate_Dev on 203.99.180.246.
CS=$(grep -m1 '"DefaultConnection"' /d/Projects/eSyncMate_V2/eSyncMate.Processor/appsettings.json | sed -E 's/.*"DefaultConnection"\s*:\s*"([^"]*)".*/\1/')
SRV=$(echo "$CS" | sed -E 's/.*Server=([^;]*);.*/\1/'); DB=$(echo "$CS" | sed -E 's/.*Database=([^;]*);.*/\1/')
USR=$(echo "$CS" | sed -E 's/.*UID=([^;]*);.*/\1/'); export SQLCMDPASSWORD=$(echo "$CS" | sed -E 's/.*PWD=([^;]*);.*/\1/')
if [ "$SRV" != "203.99.180.246,14533" ] || [ "$DB" != "eSyncmate_Dev" ]; then echo "REFUSED: appsettings does not point at the dev DB ($SRV / $DB)"; exit 9; fi
if [ "$1" = "-f" ]; then sqlcmd -S "$SRV" -d "$DB" -U "$USR" -C -b -I -i "$2" -W -s "|" -w 4000
else sqlcmd -S "$SRV" -d "$DB" -U "$USR" -C -b -I -Q "SET NOCOUNT ON; $1" -W -s "|" -w 4000; fi
