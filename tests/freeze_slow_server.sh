#!/bin/bash
# Freezes the slow practice server's open sessions (not its listener) for 15 seconds.
L=$(pgrep -o -x vsftpd -f -a | awk '$3=="/home/claude/ftpd/slow.conf"{print $1}' | head -1)
L=$(ps -eo pid,args | awk '$2=="vsftpd" && $3=="/home/claude/ftpd/slow.conf"{print $1}' | sort -n | head -1)
P=$(ps -eo pid,args | awk -v l=$L '$2=="vsftpd" && $3=="/home/claude/ftpd/slow.conf" && $1!=l{print $1}')
kill -STOP $P
(sleep 15; kill -CONT $P) >/dev/null 2>&1 &
