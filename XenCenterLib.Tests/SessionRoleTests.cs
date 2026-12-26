using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using XenAPI;
using Xunit;
using RpcServer = XcpNgCenter.Shell.Tests.JsonRpcTransportTests.RpcServer;

namespace XenCenterLib.Tests
{
    public sealed class SessionRoleTests
    {
        [Fact]
        public void LoginKeepsPermissionsAndMatchesFirstCompositeInPermissionOrder()
        {
            string[] permissions = { "vm.start", "pool-admin", "READ-ONLY", "read-only", null, "", "missing", "read-only" };
            var records = new JObject
            {
                ["leaf"] = Record("vm.start"),
                ["same-name-leaf"] = Record("read-only"),
                ["first"] = Record("read-only", "leaf"),
                ["second"] = Record("read-only", "other-leaf"),
                ["empty"] = Record("", "leaf"),
                ["unnamed"] = Record(null, "leaf"),
                ["admin"] = Record("pool-admin", "first")
            };
            using var server = LoginServer(new JArray(permissions), records);
            var session = new Session(server.Url) { Timeout = 5000 };
            using var client = session.JsonRpcClient;

            session.login_with_password("synthetic", "fixture", "2.16", "loopback");

            Assert.Equal(permissions, session.Permissions);
            Assert.Equal(new[] { "admin", "first", "unnamed", "empty", "first" }, session.Roles.Select(r => r.opaque_ref));
            Assert.Same(session.Roles[1], session.Roles[4]);
            Assert.Equal("leaf", Assert.Single(session.Roles[1].subroles).opaque_ref);
            Assert.Equal(new[]
            {
                "session.login_with_password", "pool.get_all_records", "host.get_record",
                "session.get_is_local_superuser", "session.get_rbac_permissions", "role.get_all_records"
            }, server.Requests.Select(request => (string)request["method"]));
        }

        [Fact]
        public void RepeatedSetupAppendsFreshMatchesAndFetchesRolesEvenWithoutPermissions()
        {
            var permissions = new JArray("read-only");
            var records = new JObject { ["original"] = Record("read-only", "leaf") };
            using var server = LoginServer(permissions, records, 1, 7);
            var session = new Session(server.Url, "synthetic-session");
            using var client = session.JsonRpcClient;
            var roles = session.Roles;
            Assert.Equal("original", Assert.Single(roles).opaque_ref);

            permissions.Clear();
            session.login_with_password("synthetic", "fixture");
            Assert.Empty(session.Permissions);
            Assert.Single(session.Roles);

            permissions.Add("read-only");
            records.RemoveAll();
            records["new"] = Record("read-only", "leaf");
            session.login_with_password("synthetic", "fixture");
            Assert.Same(roles, session.Roles);
            Assert.Equal(new[] { "original", "new" }, roles.Select(r => r.opaque_ref));
            Assert.Equal(3, server.Requests.Count(request => (string)request["method"] == "role.get_all_records"));
        }

        [Fact]
        public void NullRecordOnlyFailsWhenTheSearchReachesIt()
        {
            var permissions = new JArray("read-only");
            var records = new JObject
            {
                ["first"] = Record("read-only", "leaf"),
                ["invalid"] = JValue.CreateNull(),
                ["last"] = Record("pool-admin", "leaf")
            };
            using var server = LoginServer(permissions, records);
            var session = new Session(server.Url) { Timeout = 5000 };
            using var client = session.JsonRpcClient;

            session.login_with_password("synthetic", "fixture");
            Assert.Equal("first", Assert.Single(session.Roles).opaque_ref);
            permissions.Add("pool-admin");
            Assert.Throws<NullReferenceException>(() => session.login_with_password("synthetic", "fixture"));
            Assert.Equal(new[] { "first", "first" }, session.Roles.Select(r => r.opaque_ref));
        }

        [Theory]
        [InlineData(5)]
        [InlineData(6)]
        public void PreRbacVersionsSkipBothRoleRequests(int minor)
        {
            using var server = LoginServer(new JArray("read-only"), new JObject(), 1, minor);
            var session = new Session(server.Url) { Timeout = 5000 };
            using var client = session.JsonRpcClient;

            session.login_with_password("synthetic", "fixture");

            Assert.Null(session.Permissions);
            Assert.Empty(session.Roles);
            Assert.DoesNotContain(server.Requests, request =>
                (string)request["method"] is "session.get_rbac_permissions" or "role.get_all_records");
        }

        private static JObject Record(string label, params string[] subroles) =>
            new JObject { ["name_label"] = label, ["subroles"] = new JArray(subroles) };

        private static RpcServer LoginServer(JArray permissions, JObject records, int major = 2, int minor = 16) =>
            new RpcServer
            {
                ResultForRequest = request => (string)request["method"] switch
                {
                    "session.login_with_password" => new JValue("synthetic-session"),
                    "pool.get_all_records" => new JObject { ["pool"] = new JObject { ["master"] = "host" } },
                    "host.get_record" => new JObject { ["API_version_major"] = major, ["API_version_minor"] = minor },
                    "session.get_is_local_superuser" => new JValue(true),
                    "session.get_rbac_permissions" => permissions,
                    "role.get_all_records" => records,
                    _ => JValue.CreateNull()
                }
            };
    }
}
