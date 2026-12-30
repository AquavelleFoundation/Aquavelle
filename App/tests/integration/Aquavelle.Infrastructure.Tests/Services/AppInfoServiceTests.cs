// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Infrastructure.Services;

namespace Aquavelle.Infrastructure.Tests.Services;

public class AppInfoServiceTests
{
    [Fact]
    public void GetStatus_ReturnsSkeletonMetadata()
    {
        var service = new AppInfoService("/tmp/aquavelle.db");

        var status = service.GetStatus();

        Assert.Equal("Aquavelle", status.Name);
        Assert.Equal("0.4.4", status.Version);
        Assert.Equal("/tmp/aquavelle.db", status.StoragePath);
    }
}
