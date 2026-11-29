# Hotel Belvedere baked into the published Linux image for a short public review.
# The base image is the GitHub build. The scenario tool writes the hotel, then leaves the image.
ARG HOTELDRUID_IMAGE=ghcr.io/rolfeleveld/hoteldruid:blazor
FROM ${HOTELDRUID_IMAGE}

USER root
COPY scenario-out/ /opt/scenario/
ARG START
ARG END
RUN /opt/scenario/HotelDruid.Scenario --data-root /data --replace \
      --start "$START" --end "$END" --rooms 20 --occupancy 0.67 --seed 20261114 \
 && chown -R app:app /data \
 && rm -rf /opt/scenario

USER app
ENV HOTELDRUID_TRUST_PROXY=true
ENV Identity__Provider=none
