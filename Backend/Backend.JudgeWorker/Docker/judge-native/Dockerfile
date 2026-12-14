FROM docker.io/library/python:3.14-alpine3.23@sha256:f6a7dec95e6205059dccfcb07faca3ca38729ea35df01231caf1d127bacedec8 AS base

RUN addgroup -g 10001 judge && adduser -D -H -u 10001 -G judge judge && mkdir -p /submission /usr/local/libexec
COPY --chown=0:0 --chmod=0444 native-entry.py /usr/local/libexec/vp-lms-native.py
WORKDIR /tmp

FROM base AS compiler
LABEL org.vp-lms.native-judge.recipe="restricted-gcc-v3"
RUN apk add --no-cache gcc=15.2.0-r2 g++=15.2.0-r2 libstdc++-dev=15.2.0-r2 \
    musl-dev=1.2.5-r24 binutils=2.45.1-r0 \
    && test -x /usr/bin/gcc && test -x /usr/bin/g++
USER 10001:10001
RUN test -r /usr/local/libexec/vp-lms-native.py

FROM base AS runtime
LABEL org.vp-lms.native-judge.recipe="restricted-native-v3"
USER 10001:10001
RUN test -r /usr/local/libexec/vp-lms-native.py
