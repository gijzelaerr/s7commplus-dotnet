using System.Text;
using S7CommPlus.V1SessionKey;

namespace S7CommPlus;

/// <summary>S7CommPlus constants, from s7commplus <c>protocol.py</c>.</summary>
internal static class Protocol {

    public const int PROTOCOL_ID = 0x72;

    public const int V1 = 0x01;
    public const int V2 = 0x02;
    public const int V3 = 0x03;
    public const int SYSTEM_EVENT = 0xfe;

    public const int OPCODE_REQUEST = 0x31;
    public const int OPCODE_RESPONSE = 0x32;
    public const int OPCODE_NOTIFICATION = 0x33;
    public const int OPCODE_RESPONSE2 = 0x02;

    /// <summary>Function codes.</summary>
    public static class Function {

        public const int ERROR = 0x04b1;
        public const int EXPLORE = 0x04bb;
        public const int CREATE_OBJECT = 0x04ca;
        public const int DELETE_OBJECT = 0x04d4;
        public const int SET_VARIABLE = 0x04f2;
        public const int GET_VARIABLE = 0x04fc;
        public const int ADD_LINK = 0x0506;
        public const int REMOVE_LINK = 0x051a;
        public const int GET_LINK = 0x0524;
        public const int NOTIFY = 0x052e;
        public const int SET_MULTI_VARIABLES = 0x0542;
        public const int GET_MULTI_VARIABLES = 0x054c;
        public const int BEGIN_SEQUENCE = 0x0556;
        public const int END_SEQUENCE = 0x0560;
        public const int INVOKE = 0x056b;
        public const int SET_VAR_SUBSTREAMED = 0x057c;
        public const int GET_VAR_SUBSTREAMED = 0x0586;
        public const int GET_VARIABLES_ADDRESS = 0x0590;
        public const int ABORT = 0x059a;
        public const int ERROR2 = 0x05a9;
        public const int INIT_SSL = 0x05b3;

        /// <summary>The functions whose requests count on the read IntegrityId.</summary>
        internal static bool IsRead(int function) {
            return function == GET_MULTI_VARIABLES || function == EXPLORE || function == GET_VAR_SUBSTREAMED
                    || function == GET_LINK || function == GET_VARIABLE || function == GET_VARIABLES_ADDRESS;
        }

        /// <summary>The functions sent with transport flags <c>0x34</c>; the others use <c>0x36</c>.</summary>
        internal static bool UsesFlags34(int function) {
            return function == DELETE_OBJECT || function == EXPLORE || function == GET_MULTI_VARIABLES
                    || function == GET_VAR_SUBSTREAMED || function == SET_MULTI_VARIABLES || function == SET_VARIABLE;
        }
    }

    /// <summary>Element tags of the object tree.</summary>
    public static class Element {

        public const int START_OF_OBJECT = 0xa1;
        public const int TERMINATING_OBJECT = 0xa2;
        public const int ATTRIBUTE = 0xa3;
        public const int RELATION = 0xa4;
    }

    /// <summary>Well-known object, class and attribute ids (s7commplus <c>ObjectId</c> and <c>Ids</c>).</summary>
    public static class Ids {

        public const long GET_NEW_RID_ON_SERVER = 211;
        public const long CLASS_SUBSCRIPTIONS = 255;
        public const long CLASS_SUBSCRIPTION = 1001;
        public const long SUBSCRIPTION_MISSED_SENDINGS = 1002;
        public const long SUBSCRIPTION_SUBSYSTEM_ERROR = 1003;
        public const long SUBSCRIPTION_ROUTE_MODE = 1040;
        public const long SUBSCRIPTION_ACTIVE = 1041;
        public const long SUBSCRIPTION_REFERENCE_LIST = 1048;
        public const long SUBSCRIPTION_CYCLE_TIME = 1049;
        public const long SUBSCRIPTION_DISABLED = 1051;
        public const long SUBSCRIPTION_COUNT = 1052;
        public const long SUBSCRIPTION_CREDIT_LIMIT = 1053;
        public const long SUBSCRIPTION_TICKS = 1054;
        public const long SUBSCRIPTION_FUNCTION_CLASS_ID = 1082;
        public const long OBJECT_SERVER_SESSION_CONTAINER = 285;
        public const long CLASS_SERVER_SESSION = 287;
        public const long OBJECT_NULL_SERVER_SESSION = 288;
        public const long SERVER_SESSION_CLIENT_RID = 300;
        public const long SERVER_SESSION_VERSION = 306;
        public const long OBJECT_VARIABLE_TYPE_NAME = 233;

        public const long DB_VALUE_ACTUAL = 2550;
        public const long CONTROLLER_AREA_VALUE_ACTUAL = 3736;
        public const long OBJECT_QUALIFIER = 1256;
        public const long PARENT_RID = 1257;
        public const long COMPOSITION_AID = 1258;
        public const long KEY_QUALIFIER = 1259;
        public const long LID_OMS_STB_CLASSIC_BLOB = 3;
        public const long DB_ACCESS_AREA_BASE = 0x8a0e0000L;

        public const long NATIVE_THE_I_AREA_RID = 80;
        public const long NATIVE_THE_Q_AREA_RID = 81;
        public const long NATIVE_THE_M_AREA_RID = 82;
        public const long NATIVE_THE_S7_COUNTERS_RID = 83;
        public const long NATIVE_THE_S7_TIMERS_RID = 84;
        public const long NATIVE_THE_PLC_PROGRAM_RID = 3;
        public const long OBJECT_OMS_TYPE_INFO_CONTAINER = 537;
        public const long NATIVE_THE_CPU_EXEC_UNIT_RID = 52;

        public const long BLOCK_BLOCK_NUMBER = 0x9d9;
        public const long DB_CLASS_RID = 2574;
        /// <summary>ClassId of a technology object's data block, such as a SpeedAxis (DB 333 of a CPU 1512SP F-1 PN FW V4.1.6).</summary>
        public const long TECHNOLOGY_OBJECT_CLASS_RID = 4600;
        public const long EFFECTIVE_PROTECTION_LEVEL = 1842;
        public const long SERVER_SESSION_REQUEST = 303;
        public const long SERVER_SESSION_RESPONSE = 304;
        public const long SESSION_SETUP_LEGITIMATION = 1830;
        public const long STRUCT_SECURITY_KEY = 1800;
        public const long SECURITY_KEY_ID = 1825;
        public const long LEGITIMATE = 1846;
    }
}
