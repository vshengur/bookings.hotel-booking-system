FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /repo
COPY common/GuestDirectory/ common/GuestDirectory/
COPY services/notification-service/src/ services/notification-service/src/
COPY contracts/proto/guest/v1/guest.proto contracts/proto/guest/v1/
COPY services/bookings-service/src/Contracts/BookingStatusChangedV1.cs services/bookings-service/src/Contracts/
RUN dotnet publish services/notification-service/src/NotificationService.csproj -c Release -o /publish --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:9.0
WORKDIR /app
COPY --from=build /publish .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "NotificationService.dll"]
