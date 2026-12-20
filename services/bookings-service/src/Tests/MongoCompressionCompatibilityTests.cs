using System;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using NUnit.Framework;
using MassTransit;
using MassTransit.Testing;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using BookingService.Application.Interfaces;
using BookingService.Domain.Aggregates.Booking;
using BookingService.Infrastructure.Messaging.MassTransit;
using Bookings.Contracts;

namespace BookingService.Tests;

public class MongoCompressionCompatibilityTests
{
    [Test]
    public async Task MassTransitSagaCanPersistWithUpdatedDriver()
    {
        var uri = Environment.GetEnvironmentVariable("BOOKING_TEST_MONGO_URI");
        if (string.IsNullOrWhiteSpace(uri))
            Assert.Ignore("Set BOOKING_TEST_MONGO_URI to an isolated MongoDB instance");
        BsonSerializer.TryRegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));
        var database = "booking_saga_test_" + Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid();
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5));
        var booking = Booking.Create(id, Guid.NewGuid(), day, day.AddDays(1));
        var repository = new Mock<IBookingRepository>();
        repository.Setup(x => x.GetAsync(id, It.IsAny<System.Threading.CancellationToken>())).ReturnsAsync(booking);
        await using var provider = new ServiceCollection()
            .AddSingleton(Mock.Of<IMediator>())
            .AddSingleton(repository.Object)
            .AddMassTransitTestHarness(x =>
            {
                x.AddDelayedMessageScheduler();
                x.AddSagaStateMachine<BookingStateMachine, BookingState>().MongoDbRepository(r =>
                {
                    r.Connection = uri;
                    r.DatabaseName = database;
                    r.CollectionName = "booking_state";
                });
                x.UsingInMemory((ctx, cfg) => { cfg.UseDelayedMessageScheduler(); cfg.ConfigureEndpoints(ctx); });
            }).BuildServiceProvider(true);
        var harness = provider.GetRequiredService<ITestHarness>();
        harness.TestTimeout = TimeSpan.FromSeconds(15);
        try
        {
            await harness.Start();
            var saga = harness.GetSagaStateMachineHarness<BookingStateMachine, BookingState>();
            await harness.Bus.Publish(new CreateBooking(id));
            Assert.That(await saga.Exists(id, x => x.AwaitingPayment), Is.Not.Null);
            using var client = new MongoClient(uri);
            var stored = await client.GetDatabase(database).GetCollection<BsonDocument>("booking_state")
                .CountDocumentsAsync(new BsonDocument("_id", new BsonBinaryData(id, GuidRepresentation.Standard)));
            Assert.That(stored, Is.EqualTo(1));
        }
        finally
        {
            await harness.Stop();
            using var cleanup = new MongoClient(uri);
            await cleanup.DropDatabaseAsync(database);
        }
    }

    [TestCase("snappy")]
    [TestCase("zlib")]
    public async Task MongoDriverCanRoundTripCompressedMessages(string compressor)
    {
        var uri = Environment.GetEnvironmentVariable("BOOKING_TEST_MONGO_URI");
        if (string.IsNullOrWhiteSpace(uri))
            Assert.Ignore("Set BOOKING_TEST_MONGO_URI to an isolated MongoDB instance");

        var settings = MongoClientSettings.FromConnectionString(uri + (uri.Contains('?') ? "&" : "?") + "compressors=" + compressor);
        settings.ServerSelectionTimeout = TimeSpan.FromSeconds(10);
        using var client = new MongoClient(settings);
        var database = client.GetDatabase("booking_compression_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var collection = database.GetCollection<BsonDocument>("messages");
            var document = new BsonDocument { { "_id", 1 }, { "data", new string('x', 30000) } };
            await collection.InsertOneAsync(document);
            var saved = await collection.Find(new BsonDocument("_id", 1)).SingleAsync();
            Assert.That(saved["data"].AsString, Is.EqualTo(document["data"].AsString));
        }
        finally
        {
            await client.DropDatabaseAsync(database.DatabaseNamespace.DatabaseName);
        }
    }
}
