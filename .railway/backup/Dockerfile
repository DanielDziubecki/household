FROM amazon/aws-cli:2.27.49 AS awscli
FROM python:3.13-slim-trixie AS python
FROM postgres:17-trixie

# Use the upstream clients without a package install inside the worker image.
COPY --from=awscli /usr/local/aws-cli /usr/local/aws-cli
COPY --from=python /usr/local/bin/python3.13 /usr/local/bin/python3
COPY --from=python /usr/local/lib/libpython3.13.so.1.0 /usr/local/lib/
COPY --from=python /usr/local/lib/python3.13 /usr/local/lib/python3.13
RUN ldconfig && ln -s /usr/local/aws-cli/v2/current/bin/aws /usr/local/bin/aws

WORKDIR /opt/backup
COPY backup.sh backup.py ./
USER postgres
ENTRYPOINT ["/bin/sh", "/opt/backup/backup.sh"]
CMD []
