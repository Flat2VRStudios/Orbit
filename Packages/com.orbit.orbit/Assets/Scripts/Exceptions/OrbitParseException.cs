using System;

namespace Orbit.Exceptions {
    /// <summary>
    /// An exception thrown while a view was being parsed, with where it happened added to the message: the view, the element, the attribute and the host
    /// The exception that was thrown is the InnerException
    /// </summary>
    public class OrbitParseException : Exception {
        public string Attribute { get; }
        /// <summary>
        /// False while only the attribute is known, OrbitParser.RenderNode then adds the element and the view
        /// </summary>
        public bool HasLocation { get; }

        public OrbitParseException(Exception cause, string attribute) : base(cause.Message, cause) {
            Attribute = attribute;
        }

        public OrbitParseException(Exception cause, string attribute, string location) : base($"{cause.Message} -- {location}", cause) {
            Attribute = attribute;
            HasLocation = true;
        }
    }
}
