# Offline disposable Ubuntu 24.04 fixture with Python 3 and the app user (1654).
FROM rk-stateless-local:1012-agent
USER root
COPY *.deb /tmp/cluster-packages/
RUN set -eu; cd /tmp/cluster-packages; test "$(ls -1 *.deb | wc -l)" = 5; \
    printf '%s\n' \
        '2bcb554edd33141ac5d54579fd8ab9dc5dbeca255a0a5e29cca7ece9afa7d21e  mysql-community-client-core_8.4.13-1ubuntu24.04_amd64.deb' \
        '6812f8ab63482a3065da19a7cf807f0999073476ed6131561799e6ba9ec8bcc7  mysql-community-client-plugins_8.4.13-1ubuntu24.04_amd64.deb' \
        '66269aaf941bee02390df98c7b69ee01eb918298a18f10882202d113aa0f1e62  mysql-community-server-core_8.4.13-1ubuntu24.04_amd64.deb' \
        'b1c4ebee35cfc85481443171e6e09943f3b0b530901fdf4fd6a864e242c2a1a5  libaio1t64_0.3.113-6build1_amd64.deb' \
        '508daa855e99959acaa945e6a89d218e0be6b5727fd28773580942ff37cf5805  libnuma1_2.0.18-1build1_amd64.deb' \
        | sha256sum -c -; \
    for pkg in *.deb; do dpkg-deb -x "$pkg" /; done; \
    /usr/sbin/mysqld --no-defaults --version; /usr/bin/innochecksum --version
USER app
