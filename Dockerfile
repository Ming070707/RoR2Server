FROM debian:bookworm-slim
RUN apt-get update -o Acquire::Retries=3 \
    && apt-get install -y --no-install-recommends wine64 xvfb xauth libgl1-mesa-dri libgl1 libasound2 libpulse0 gettext-base fonts-liberation ca-certificates \
    && rm -rf /var/lib/apt/lists/*
RUN useradd --create-home --uid 10001 server && mkdir /game && chown server:server /game
COPY config.cfg /app/config.cfg
COPY --chmod=755 entrypoint.sh /app/entrypoint.sh
USER server
ENV WINEPREFIX=/home/server/.wine WINEDEBUG=-all
WORKDIR /game
ENTRYPOINT ["/app/entrypoint.sh"]
