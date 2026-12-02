FROM docker.io/library/python:3.14-alpine3.23@sha256:f6a7dec95e6205059dccfcb07faca3ca38729ea35df01231caf1d127bacedec8

LABEL org.vp-lms.python-judge.recipe="restricted-python-v1"
RUN addgroup -g 10001 judge && adduser -D -H -u 10001 -G judge judge && mkdir -p /submission
COPY --chmod=0444 judge-entry.py /usr/local/libexec/vp-lms-judge.py
WORKDIR /tmp
USER 10001:10001
