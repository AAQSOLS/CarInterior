namespace CarInterior.Tests.Infrastructure;

/// <summary>
/// Every test that touches PostgreSQL joins this collection: ONE fixture (one reset + migrate) and the classes run one after
/// another. Without it xUnit runs classes in parallel and one class's schema reset could wipe another's data mid-test.
/// </summary>
[CollectionDefinition(Name)]
public sealed class DbCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "db";
}
