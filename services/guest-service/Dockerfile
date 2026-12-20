FROM golang:1.25-alpine AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN go mod download
COPY . .
RUN CGO_ENABLED=0 go build -trimpath -o /guest-service .

FROM scratch
LABEL org.hotel-booking.guest-storage="2"
COPY --from=build /etc/ssl/certs/ca-certificates.crt /etc/ssl/certs/
COPY --from=build /guest-service /guest-service
USER 65532:65532
EXPOSE 8080 9090
ENTRYPOINT ["/guest-service"]
