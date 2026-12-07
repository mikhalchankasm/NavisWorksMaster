using System;
using System.Collections.Generic;

namespace NavisHelper.Agent.Contracts
{
    public sealed class BcfDocument
    {
        public BcfProject Project { get; set; }
        public List<BcfTopic> Topics { get; set; } = new List<BcfTopic>();
    }

    public sealed class BcfProject
    {
        public string ProjectId { get; set; }
        public string Name { get; set; }
    }

    public sealed class BcfTopic
    {
        public Guid Guid { get; set; }
        public string TopicType { get; set; }
        public string TopicStatus { get; set; }
        public string Title { get; set; }
        public string Priority { get; set; }
        public List<string> Labels { get; set; } = new List<string>();
        public DateTimeOffset CreationDate { get; set; }
        public string CreationAuthor { get; set; }
        public DateTimeOffset? ModifiedDate { get; set; }
        public string ModifiedAuthor { get; set; }
        public string AssignedTo { get; set; }
        public string Description { get; set; }
        public List<BcfComment> Comments { get; set; } = new List<BcfComment>();
        public BcfViewpoint Viewpoint { get; set; }
        public byte[] SnapshotPng { get; set; }
        public Func<byte[]> SnapshotPngLoader { get; set; }
    }

    public sealed class BcfComment
    {
        public Guid Guid { get; set; }
        public DateTimeOffset Date { get; set; }
        public string Author { get; set; }
        public string Text { get; set; }
        public bool ReferencesViewpoint { get; set; }
    }

    public sealed class BcfViewpoint
    {
        public Guid Guid { get; set; }
        public bool DefaultVisibility { get; set; } = true;
        public List<BcfComponent> SelectedComponents { get; set; } = new List<BcfComponent>();
        public BcfPerspectiveCamera PerspectiveCamera { get; set; }
        public BcfOrthogonalCamera OrthogonalCamera { get; set; }
        public List<BcfClippingPlane> ClippingPlanes { get; set; } = new List<BcfClippingPlane>();
    }

    public struct BcfVector
    {
        public BcfVector(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
    }

    public sealed class BcfPerspectiveCamera
    {
        public BcfVector ViewPoint { get; set; }
        public BcfVector Direction { get; set; }
        public BcfVector UpVector { get; set; }
        public double FieldOfView { get; set; }
        public double? AspectRatio { get; set; }
    }

    public sealed class BcfOrthogonalCamera
    {
        public BcfVector ViewPoint { get; set; }
        public BcfVector Direction { get; set; }
        public BcfVector UpVector { get; set; }
        public double ViewToWorldScale { get; set; }
        public double? AspectRatio { get; set; }
    }

    public sealed class BcfClippingPlane
    {
        public BcfVector Location { get; set; }
        public BcfVector Direction { get; set; }
    }

    public sealed class BcfComponent
    {
        public string IfcGuid { get; set; }
        public string OriginatingSystem { get; set; }
        public string AuthoringToolId { get; set; }
    }
}
