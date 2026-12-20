using Xunit;

public class PaymentsTests
{
    private static PaymentsDatabase NewDatabase()
    {
        var path = Path.Combine(Path.GetTempPath(), "vyshmarket_" + Guid.NewGuid().ToString("N") + ".db");
        var db = new PaymentsDatabase(path);
        db.Initialize();
        return db;
    }

    [Fact]
    public void AccountStartsWithZero()
    {
        var db = NewDatabase();
        Assert.True(db.CreateAccount("student1"));
        Assert.Equal(0L, db.GetBalance("student1"));
        Assert.False(db.CreateAccount("student1"));
    }

    [Fact]
    public void TopUpAddsMoney()
    {
        var db = NewDatabase();
        db.CreateAccount("student1");
        Assert.Equal(100L, db.TopUp("student1", 100));
        Assert.Equal(150L, db.TopUp("student1", 50));
    }

    [Fact]
    public void DuplicateMessageDoesNotChargeAgain()
    {
        var db = NewDatabase();
        db.CreateAccount("student1");
        db.TopUp("student1", 100);
        var message = new PaymentRequest("event1", "order1", "student1", 40);

        db.ProcessPayment(message);
        db.ProcessPayment(message);

        Assert.Equal(60L, db.GetBalance("student1"));
        Assert.Single(db.GetUnsent());
    }

    [Fact]
    public void SecondMessageForSameOrderDoesNotChargeAgain()
    {
        var db = NewDatabase();
        db.CreateAccount("student1");
        db.TopUp("student1", 100);

        db.ProcessPayment(new PaymentRequest("event1", "order1", "student1", 40));
        db.ProcessPayment(new PaymentRequest("event2", "order1", "student1", 40));

        Assert.Equal(60L, db.GetBalance("student1"));
        Assert.Single(db.GetUnsent());
    }

    [Fact]
    public void NotEnoughMoneyKeepsBalance()
    {
        var db = NewDatabase();
        db.CreateAccount("student1");
        db.TopUp("student1", 10);

        db.ProcessPayment(new PaymentRequest("event1", "order1", "student1", 30));

        Assert.Equal(10L, db.GetBalance("student1"));
        Assert.Contains("\"success\":false", db.GetUnsent()[0].payload);
    }

    [Fact]
    public void ParallelTopUpsAreNotLost()
    {
        var db = NewDatabase();
        db.CreateAccount("student1");

        Parallel.For(0, 10, _ => db.TopUp("student1", 10));

        Assert.Equal(100L, db.GetBalance("student1"));
    }
}
