using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FluentAssertions;
using TotalCommander.DockerPlugin.Remote;
using TotalCommander.DockerPlugin.Volumes;
using TotalCommander.Plugin.FileSystem.Interface.Extensions.Models;
using Xunit;
using ModelDirectory = TotalCommander.Plugin.FileSystem.Models.Directory;
using ModelEntry = TotalCommander.Plugin.FileSystem.Models.Entry;
using ModelFile = TotalCommander.Plugin.FileSystem.Models.File;

namespace TotalCommander.Plugin.UnitTests.DockerPlugin.Remote;

public class CrossNodeCopyTests
{
    [Fact]
    public void CopyFile_BetweenEndpoints_TransfersContent()
    {
        var source = new MemoryEndpoint();
        source.Put("/src/a.txt", "hello");
        var destination = new MemoryEndpoint();

        var result = VolumeCopier.Copy(source, "/src/a.txt", destination, "/dst/a.txt", overwrite: false, removeSource: false);

        result.Should().Be(CopyResult.Success);
        destination.Read("/dst/a.txt").Should().Equal(Encoding.UTF8.GetBytes("hello"));
    }

    [Fact]
    public void CopyDirectory_RecursesThroughListing()
    {
        var source = new MemoryEndpoint();
        source.Put("/src/sub/a.txt", "a");
        source.Put("/src/sub/nested/b.txt", "b");
        var destination = new MemoryEndpoint();

        var result = VolumeCopier.Copy(source, "/src/sub", destination, "/dst/sub", overwrite: false, removeSource: false);

        result.Should().Be(CopyResult.Success);
        destination.Read("/dst/sub/a.txt").Should().Equal(Encoding.UTF8.GetBytes("a"));
        destination.Read("/dst/sub/nested/b.txt").Should().Equal(Encoding.UTF8.GetBytes("b"));
    }

    [Fact]
    public void CopyFile_WhenTargetExistsAndNoOverwrite_ReturnsExists()
    {
        var source = new MemoryEndpoint();
        source.Put("/src/a.txt", "new");
        var destination = new MemoryEndpoint();
        destination.Put("/dst/a.txt", "old");

        var result = VolumeCopier.Copy(source, "/src/a.txt", destination, "/dst/a.txt", overwrite: false, removeSource: false);

        result.Should().Be(CopyResult.Exists);
        destination.Read("/dst/a.txt").Should().Equal(Encoding.UTF8.GetBytes("old"));
    }

    [Fact]
    public void CopyFile_WithoutRemoveSource_KeepsSource()
    {
        var source = new MemoryEndpoint();
        source.Put("/src/a.txt", "keep");
        var destination = new MemoryEndpoint();

        VolumeCopier.Copy(source, "/src/a.txt", destination, "/dst/a.txt", overwrite: true, removeSource: false);

        source.HasFile("/src/a.txt").Should().BeTrue();
    }

    [Fact]
    public void MoveFile_RemovesSourceAfterSuccessfulCopy()
    {
        var source = new MemoryEndpoint();
        source.Put("/src/a.txt", "move");
        var destination = new MemoryEndpoint();

        VolumeCopier.Copy(source, "/src/a.txt", destination, "/dst/a.txt", overwrite: true, removeSource: true);

        source.HasFile("/src/a.txt").Should().BeFalse();
        destination.HasFile("/dst/a.txt").Should().BeTrue();
    }

    [Fact]
    public void MoveDirectory_CopiesAndKeepsSource_BecauseDeletesAreNotRecursive()
    {
        var source = new MemoryEndpoint();
        source.Put("/src/sub/a.txt", "a");
        var destination = new MemoryEndpoint();

        VolumeCopier.Copy(source, "/src/sub", destination, "/dst/sub", overwrite: true, removeSource: true);

        destination.HasFile("/dst/sub/a.txt").Should().BeTrue();
        source.HasFile("/src/sub/a.txt").Should().BeTrue();
    }

    [Fact]
    public void ContainerEndpoint_OpenRead_RunsDockerExecInsideContainer()
    {
        var session = new FakeSession((_, _) => new SshResult(0, Encoding.UTF8.GetBytes("data"), ""));
        var endpoint = new ContainerFileEndpoint(session, "nginx");

        using var stream = endpoint.OpenRead("/etc/hosts");

        session.Commands.Single().Should().Contain("'docker' 'exec' '-i' 'nginx'").And.Contain("'/etc/hosts'");
        new StreamReader(stream).ReadToEnd().Should().Be("data");
    }

    [Fact]
    public void ContainerEndpoint_WriteAll_SendsContentAsStdin()
    {
        var session = new FakeSession((_, _) => new SshResult(0, [], ""));
        var endpoint = new ContainerFileEndpoint(session, "nginx");

        var result = endpoint.WriteAll("/tmp/x.txt", new MemoryStream(Encoding.UTF8.GetBytes("payload")), overwrite: true);

        result.Should().Be(CopyResult.Success);
        session.LastStdin.Should().Equal(Encoding.UTF8.GetBytes("payload"));
    }

    [Fact]
    public void ContainerEndpoint_OpenRead_RefusesFilesLargerThanTenMegabytes()
    {
        var oversized = new byte[10 * 1024 * 1024 + 1];
        var session = new FakeSession((_, _) => new SshResult(0, oversized, ""));
        var endpoint = new ContainerFileEndpoint(session, "nginx");

        var act = () => endpoint.OpenRead("/var/big.bin");

        act.Should().Throw<RemoteVolumeException>().WithMessage("*10 MiB*");
    }

    private sealed class MemoryEndpoint : IFileEndpoint
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);

        private readonly HashSet<string> _directories = new(StringComparer.Ordinal);

        public void Put(string path, string text)
        {
            _files[path] = Encoding.UTF8.GetBytes(text);
            AddAncestors(path);
        }

        public bool HasFile(string path) => _files.ContainsKey(path);

        public byte[] Read(string path) => _files[path];

        public IEnumerable<ModelEntry> List(string absoluteDirectory)
        {
            var directories = _directories
                .Where(d => Parent(d) == absoluteDirectory)
                .Select(d => (ModelEntry)new ModelDirectory(Name(d)));

            var files = _files.Keys
                .Where(f => Parent(f) == absoluteDirectory)
                .Select(f => (ModelEntry)new ModelFile(Name(f), (ulong)_files[f].Length));

            return directories.Concat(files).ToList();
        }

        public Stream OpenRead(string absolutePath) => new MemoryStream(_files[absolutePath], writable: false);

        public CopyResult WriteAll(string absolutePath, Stream content, bool overwrite)
        {
            if (!overwrite && _files.ContainsKey(absolutePath))
                return CopyResult.Exists;

            using var buffer = new MemoryStream();
            content.CopyTo(buffer);
            _files[absolutePath] = buffer.ToArray();
            AddAncestors(absolutePath);

            return CopyResult.Success;
        }

        public bool IsDirectory(string absolutePath) => _directories.Contains(absolutePath);

        public string Combine(string directory, string name) => directory.TrimEnd('/') + "/" + name;

        public void CreateDirectory(string absolutePath)
        {
            _directories.Add(absolutePath);
            AddAncestors(absolutePath);
        }

        public void DeleteFile(string absolutePath) => _files.Remove(absolutePath);

        public void DeleteDirectory(string absolutePath) => _directories.Remove(absolutePath);

        public CopyResult Rename(string source, string destination, bool overwrite) => CopyResult.Success;

        private void AddAncestors(string path)
        {
            var index = path.LastIndexOf('/');
            while (index > 0)
            {
                var directory = path[..index];
                _directories.Add(directory);
                index = directory.LastIndexOf('/');
            }
        }

        private static string Parent(string path) => path[..path.LastIndexOf('/')];

        private static string Name(string path) => path[(path.LastIndexOf('/') + 1)..];
    }

    private sealed class FakeSession(Func<string, byte[]?, SshResult> respond) : ISshSession
    {
        public List<string> Commands { get; } = [];

        public byte[]? LastStdin { get; private set; }

        public SshResult Execute(string command, byte[]? stdin = null)
        {
            Commands.Add(command);
            LastStdin = stdin;
            return respond(command, stdin);
        }

        public void Dispose()
        {
        }
    }
}
