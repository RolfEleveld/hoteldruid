FROM nginx:1.27-alpine

RUN apk add --no-cache certbot ca-certificates

COPY start.sh /start.sh
RUN chmod +x /start.sh

EXPOSE 80 443

ENTRYPOINT ["/start.sh"]
